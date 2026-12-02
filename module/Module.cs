using System;
using System.IO;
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
    public string Version => "0.2.0-hotreload";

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

    private string DumpPath =>
        Path.Combine(_host.ConfigDirectory, "SilkLedger", "snapshot.json");

    public void Start(IModuleHost host)
    {
        _host = host;

        _config = new ConfigFile(
            Path.Combine(host.ConfigDirectory, "io.github.weihua.silkledger.cfg"), true);

        var dataDir = Path.Combine(host.ModuleDirectory, "data");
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

            if (_overlay.IsShown)
            {
                // 方向键切区域（界面调试统一用方向键）
                if (Input.GetKeyDown(KeyCode.LeftArrow)) _overlay.CycleZone(-1);
                if (Input.GetKeyDown(KeyCode.RightArrow)) _overlay.CycleZone(1);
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
