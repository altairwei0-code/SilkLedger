using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using SilkLedger.Contract;
using UnityEngine;

namespace SilkLedger.Module;

/// <summary>
/// 可热重载的业务模块。宿主负责生命周期，这里只做实际工作。
///
/// 与旧版的区别：不再是 BaseUnityPlugin，由宿主驱动 Start/Update/Stop。
/// 配置项仍走 BepInEx 的 ConfigFile，但需要自己创建。
/// </summary>
public sealed class SilkLedgerModule : IModule
{
    public string Version => "0.2.1-hotreload";

    private IModuleHost _host = null!;
    private ConfigFile _config = null!;

    private GameSnapshot _snapshot = null!;
    private PinIndex? _pins;
    private Route? _route;
    private LedgerOverlay _overlay = null!;
    private DiagLocalization? _diag;

    private ConfigEntry<KeyCode> _dumpKey = null!;
    private ConfigEntry<KeyCode> _overlayKey = null!;
    private ConfigEntry<bool> _autoDump = null!;
    private ConfigEntry<float> _autoDumpInterval = null!;

    private string _lastScene = "";
    private float _nextAuto;
    private bool _updateErrorLogged;
    private float _nextLearnCheck;
    /// <summary>上一次看到的能力状态，用来发现「刚刚拿到」的那一刻。</summary>
    private Dictionary<string, bool> _lastAbilities = new();

    private string DumpPath =>
        Path.Combine(_host.ConfigDirectory, "SilkLedger", "snapshot.json");

    /// <summary>
    /// 运行时学到的「某能力在哪个场景首次变 true」。
    /// 祠坛那三个能力（丝矛 / 丝球 / 丝刃冲刺）共用一套 9 分支模板，
    /// 静态数据读不出具体是哪一处，只能靠这里补。
    /// </summary>
    private string LearnedPath =>
        Path.Combine(_host.ConfigDirectory, "SilkLedger", "learned_abilities.json");

    public void Start(IModuleHost host)
    {
        _host = host;

        _config = new ConfigFile(
            Path.Combine(host.ConfigDirectory, "io.github.weihua.silkledger.cfg"), true);

        var dataDir = Path.Combine(host.PluginRoot, "data");
        _pins = PinIndex.Load(Path.Combine(dataDir, "pins.json"), MakeLogSource(host));
        _route = Route.Load(Path.Combine(dataDir, "route.json"), MakeLogSource(host));

        _snapshot = new GameSnapshot(MakeLogSource(host), _pins, _route);
        _overlay = new LedgerOverlay(MakeLogSource(host));
        _diag = new DiagLocalization(MakeLogSource(host));
        _overlay.SetRoute(_route);

        _dumpKey = _config.Bind("General", "Dump Key", KeyCode.F9,
            "手动导出当前进度到 snapshot.json");
        _overlayKey = _config.Bind("General", "Overlay Key", KeyCode.F8,
            "呼出/关闭进度面板");
        _autoDump = _config.Bind("General", "Auto Dump", true,
            "换场景时自动导出。只写自己的 JSON，不碰存档。");
        _autoDumpInterval = _config.Bind("General", "Auto Dump Interval", 3f,
            "自动导出的最小间隔（秒）。");

        host.Log($"[module] v{Version} 已启动，导出到 {DumpPath}");
    }

    public void Stop()
    {
        try { _overlay?.Dispose(); } catch { }
        _host.Log("[module] 已停止");
    }

    public void Update()
    {
        try
        {
            if (Input.GetKeyDown(_dumpKey.Value)) Dump("手动");

            if (Input.GetKeyDown(_overlayKey.Value))
            {
                if (!_overlay.IsShown) TryUpdateOverlay();
                _overlay.Toggle();
            }

            // 能力可能在原地拿到（不过场景），所以每帧都对比一次。
            // 一次 SetPlayerDataBool 很快，靠换场景事件抓会漏。
            if (_snapshot.IsSaveLoaded) LearnAbilities(SceneOf());

            if (_overlay.IsShown)
            {
                // 方向键切区域（界面调试统一用方向键）
                if (Input.GetKeyDown(KeyCode.LeftArrow)) _overlay.CycleZone(-1);
                if (Input.GetKeyDown(KeyCode.RightArrow)) _overlay.CycleZone(1);
                // 上下滚动缺失列表
                if (Input.GetKeyDown(KeyCode.UpArrow)) _overlay.ScrollMissing(-1);
                if (Input.GetKeyDown(KeyCode.DownArrow)) _overlay.ScrollMissing(1);
            }

            if (Input.GetKeyDown(KeyCode.F10)) _diag?.Run();

            if (!_autoDump.Value || Time.unscaledTime < _nextAuto) return;

            var scene = _snapshot.IsSaveLoaded ? SceneOf() : "";
            if (string.IsNullOrEmpty(scene) || scene == _lastScene) return;

            _lastScene = scene;
            _nextAuto = Time.unscaledTime + _autoDumpInterval.Value;
            Dump("换场景");
        }
        catch (Exception e)
        {
            if (!_updateErrorLogged)
            {
                _updateErrorLogged = true;
                _host.Error($"[module] Update 出错（已抑制重复）: {e}");
            }
        }
    }

    /// <summary>
    /// 对比能力状态，新变 true 的记下当前场景/区域。
    /// 只追加不覆盖，已经学到的不会被后来的场景改掉。
    /// </summary>
    private void LearnAbilities(string scene)
    {
        try
        {
            // 每帧调用，没有新解锁就别碰磁盘
            var now = Time.unscaledTime;
            if (now < _nextLearnCheck) return;
            _nextLearnCheck = now + 0.25f;

            var r = _snapshot.Build();
            if (r == null) return;

            var learned = LoadLearned();
            var changed = false;

            foreach (var a in r.Abilities)
            {
                var wasOwned = _lastAbilities.TryGetValue(a.Field, out var prev) && prev;
                _lastAbilities[a.Field] = a.Owned;

                // 从「没有」变成「有」的那一帧
                if (!a.Owned || wasOwned) continue;
                if (learned.Any(x => x.Field == a.Field)) continue;

                learned.Add(new LearnedAbility
                {
                    Field = a.Field,
                    Label = a.Label,
                    Scene = scene,
                    Zone = r.Zone,
                    ZoneName = r.ZoneName,
                });
                changed = true;
                _host.Log($"[learn] {a.Label} 首次出现在 {scene} ({r.ZoneName})");
            }

            if (!changed) return;
            Directory.CreateDirectory(Path.GetDirectoryName(LearnedPath)!);
            File.WriteAllText(LearnedPath, ToJson(learned));
        }
        catch (Exception e)
        {
            _host.Warn($"[learn] 记录能力来源失败: {e.Message}");
        }
    }

    private sealed class LearnedAbility
    {
        public string Field = "";
        public string Label = "";
        public string Scene = "";
        public string Zone = "";
        public string ZoneName = "";
    }

    /// <summary>写成对象数组，读的时候直接复用 MiniJson 的数组解析。</summary>
    private static string ToJson(List<LearnedAbility> rows)
    {
        var w = new JsonWriter();
        w.BeginArray();
        foreach (var a in rows)
        {
            w.BeginObject();
            w.Prop("field", a.Field).Prop("label", a.Label)
             .Prop("scene", a.Scene).Prop("zone", a.Zone).Prop("zoneName", a.ZoneName);
            w.EndObject();
        }
        w.EndArray();
        return w.ToString();
    }

    private List<LearnedAbility> LoadLearned()
    {
        try
        {
            if (!File.Exists(LearnedPath)) return new();
            return MiniJson.ParseArrayOfObjects(File.ReadAllText(LearnedPath))
                .Select(o => new LearnedAbility
                {
                    Field = MiniJson.Str(o, "field"),
                    Label = MiniJson.Str(o, "label"),
                    Scene = MiniJson.Str(o, "scene"),
                    Zone = MiniJson.Str(o, "zone"),
                    ZoneName = MiniJson.Str(o, "zoneName"),
                })
                .Where(a => !string.IsNullOrEmpty(a.Field))
                .ToList();
        }
        catch { return new(); }
    }

    private void TryUpdateOverlay()
    {
        try
        {
            if (!_snapshot.IsSaveLoaded) return;
            var r = _snapshot.Build();
            if (r != null) _overlay.SetReport(r);
        }
        catch (Exception e) { _host.Error($"[module] 刷新面板失败: {e}"); }
    }

    private static string SceneOf()
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.GetName().Name != "Assembly-CSharp") continue;
            var t = asm.GetType("GameManager", false);
            var inst = t?.GetProperty("instance",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static)?.GetValue(null);
            if (inst == null) return "";
            return t!.GetField("sceneName",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance)?.GetValue(inst) as string ?? "";
        }
        return "";
    }

    private void Dump(string reason)
    {
        try
        {
            if (!_snapshot.IsSaveLoaded)
            {
                _host.Log($"[{reason}] 还没进存档，跳过");
                return;
            }

            var r = _snapshot.Build();
            if (r == null) { _host.Warn($"[{reason}] 读不到 PlayerData"); return; }

            Directory.CreateDirectory(Path.GetDirectoryName(DumpPath)!);
            File.WriteAllText(DumpPath, _snapshot.ToJson(r));
            _overlay.SetReport(r);

            _host.Log($"[{reason}] {r.ZoneName} / {r.Scene} | 完成度 {r.CompletionPercent}% | " +
                      $"能力 {r.Abilities.FindAll(a => a.Owned).Count}/{r.Abilities.Count} | " +
                      $"工具 {r.Owned("Tool")}/{r.Total("Tool")} | " +
                      $"收藏 {r.Owned("Collectable")}/{r.Total("Collectable")} | " +
                      $"遗物 {r.Owned("Relic")}/{r.Total("Relic")} | " +
                      $"区域 {r.Zones.Count}");
        }
        catch (Exception e)
        {
            _host.Error($"[module] 导出失败: {e}");
        }
    }

    /// <summary>
    /// 现有代码用 BepInEx 的 ManualLogSource，这里做一个适配，
    /// 让它们继续按老接口工作，避免大改。
    /// </summary>
    private static BepInEx.Logging.ManualLogSource MakeLogSource(IModuleHost host)
    {
        var source = new BepInEx.Logging.ManualLogSource("SilkLedger");
        BepInEx.Logging.Logger.Sources.Add(source);
        return source;
    }
}
