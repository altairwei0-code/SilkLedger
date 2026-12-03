using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace SilkLedger;

/// <summary>
/// 追踪 QuickMap（走路时按 TAB 的小地图）的开关。
///
/// 为什么不用反射读字段：试过 GameManager.isPaused（恒为 false）、
/// InventoryWideMap.activeInHierarchy（那是背包大地图，跟 QuickMap 不同步）。
/// 唯一可靠的信号是这两个方法本身，所以直接 hook：
///   GameMap.TryOpenQuickMap()  -> 打开
///   GameMap.CloseQuickMap()    -> 关闭
///
/// 只记录状态，不改游戏行为（Postfix 里只写自己的标志）。
/// </summary>
public sealed class QuickMapWatcher
{
    private readonly ManualLogSource _log;
    private Harmony? _harmony;
    private bool _applied;

    /// <summary>QuickMap 是否开着。由 hook 维护。</summary>
    public static bool IsOpen { get; private set; }

    public QuickMapWatcher(ManualLogSource log) => _log = log;

    public void Install()
    {
        try
        {
            if (_applied) return;

            var gameMap = AccessTools.TypeByName("GameMap");
            if (gameMap == null)
            {
                _log.LogWarning("[qmap] 找不到 GameMap 类型，追踪将不可用");
                return;
            }

            var open = AccessTools.Method(gameMap, "TryOpenQuickMap");
            var close = AccessTools.Method(gameMap, "CloseQuickMap");
            if (open == null || close == null)
            {
                _log.LogWarning($"[qmap] 找不到方法 open={open != null} close={close != null}");
                return;
            }

            _harmony = new Harmony("io.github.weihua.silkledger.qmap");

            _harmony.Patch(open, postfix: new HarmonyMethod(
                typeof(QuickMapWatcher).GetMethod(nameof(OnOpen),
                    BindingFlags.Static | BindingFlags.NonPublic)));

            _harmony.Patch(close, postfix: new HarmonyMethod(
                typeof(QuickMapWatcher).GetMethod(nameof(OnClose),
                    BindingFlags.Static | BindingFlags.NonPublic)));

            _applied = true;
            _log.LogInfo("[qmap] 已挂上 QuickMap 开合监听");
        }
        catch (Exception e)
        {
            _log.LogError($"[qmap] 挂载失败: {e}");
            _applied = false;
        }
    }

    /// <summary>
    /// patch 是否已生效。Module 用它决定要不要退回「靠地图 UI 状态猜」的旧方案。
    /// 现在 MapStateProbe 还留着（虽然 QuickMap 那条判据不准），
    /// 但没接进追踪逻辑。如果 patch 失败就该接回来，至少不至于完全不显示。
    /// </summary>
    public bool IsInstalled => _applied;

    /// <summary>
    /// TryOpenQuickMap 返回 bool（true = 真的打开了），
    /// 用 __result 判断，避免「调了但没开」（比如没地图时）误判。
    /// </summary>
    private static void OnOpen(bool __result)
    {
        if (!__result) return;
        IsOpen = true;
        Changed?.Invoke(true);
    }

    private static void OnClose()
    {
        IsOpen = false;
        Changed?.Invoke(false);
    }

    /// <summary>状态变化回调（bool = 现在是否打开）。</summary>
    public static event Action<bool>? Changed;

    public void Uninstall()
    {
        try
        {
            Changed = null;
            _harmony?.UnpatchSelf();
            _harmony = null;
            _applied = false;
            IsOpen = false;
        }
        catch { }
    }
}
