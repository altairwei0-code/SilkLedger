using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace SilkLedger;

[BepInAutoPlugin(id: "io.github.weihua.silkledger")]
public partial class SilkLedgerPlugin : BaseUnityPlugin
{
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

    internal static string DumpPath =>
        Path.Combine(Paths.ConfigPath, "SilkLedger", "snapshot.json");

    private void Awake()
    {
        // 位置数据放在插件自己目录下
        var dataDir = Path.Combine(Path.GetDirectoryName(Info.Location) ?? ".", "data");
        _pins = PinIndex.Load(Path.Combine(dataDir, "pins.json"), Logger);
        _route = Route.Load(Path.Combine(dataDir, "route.json"), Logger);

        _snapshot = new GameSnapshot(Logger, _pins, _route);
        _overlay = new LedgerOverlay(Logger);
        _diag = new DiagLocalization(Logger);
        _overlay.SetRoute(_route);

        _dumpKey = Config.Bind("General", "Dump Key", KeyCode.F9,
            "手动导出当前进度到 snapshot.json");

        _overlayKey = Config.Bind("General", "Overlay Key", KeyCode.F8,
            "呼出/关闭进度面板");

        _autoDump = Config.Bind("General", "Auto Dump", true,
            "换场景时自动导出。只写自己的 JSON，不碰存档。");

        _autoDumpInterval = Config.Bind("General", "Auto Dump Interval", 3f,
            "自动导出的最小间隔（秒）。");

        Logger.LogInfo($"SilkLedger {Name} 已加载，导出到 {DumpPath}");
    }

    private void Update()
    {
        // 整个 Update 包在 try/catch 里：mod 抛出的异常会打断 Unity 主循环，
        // 必须拦住，宁可功能失效也不能让游戏崩。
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
                // 方向键切区域（后续所有界面调试统一用方向键）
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
            // 只记一次，避免每帧刷屏
            if (!_updateErrorLogged)
            {
                _updateErrorLogged = true;
                Logger.LogError($"Update 出错（已抑制重复）: {e}");
            }
        }
    }

    private bool _updateErrorLogged;

    private void TryUpdateOverlay()
    {
        try
        {
            if (!_snapshot.IsSaveLoaded) return;
            var r = _snapshot.Build();
            if (r != null) _overlay.SetReport(r);
        }
        catch (Exception e)
        {
            Logger.LogError($"刷新面板数据失败: {e}");
        }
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
                Logger.LogInfo($"[{reason}] 还没进存档（当前场景 {SceneOf()}），跳过");
                return;
            }

            var r = _snapshot.Build();
            if (r == null) { Logger.LogWarning($"[{reason}] 读不到 PlayerData"); return; }

            Directory.CreateDirectory(Path.GetDirectoryName(DumpPath)!);
            File.WriteAllText(DumpPath, _snapshot.ToJson(r));
            _overlay.SetReport(r);

            Logger.LogInfo($"[{reason}] {r.ZoneName} / {r.Scene} | 完成度 {r.CompletionPercent}% | " +
                           $"能力 {r.Abilities.FindAll(a => a.Owned).Count}/{r.Abilities.Count} | " +
                           $"工具 {r.Owned("Tool")}/{r.Total("Tool")} | " +
                           $"收藏 {r.Owned("Collectable")}/{r.Total("Collectable")} | " +
                           $"遗物 {r.Owned("Relic")}/{r.Total("Relic")} | " +
                           $"区域 {r.Zones.Count}");
        }
        catch (Exception e)
        {
            Logger.LogError($"导出失败: {e}");
        }
    }
}
