using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace SilkLedger;

/// <summary>
/// 判断「玩家是不是正开着走路时按 TAB 的小地图（QuickMap）」。
///
/// 为什么要这个：主人要求追踪指引只在看地图时出现，平时不能破坏沉浸感。
///
/// 注意区分两种地图：
///   - 背包里的大地图（InventoryWideMap）—— 不是这个
///   - 走路时按 TAB 的 QuickMap —— 才是这个
///
/// QuickMap 没有独立的开合字段，但打开时游戏会暂停（GameManager.isPaused）。
/// 实测依据：GameManager 上有 isPaused 字段和 GamePausedChange 事件。
///
/// 所以主判据用 isPaused；InventoryWideMap.activeInHierarchy 作为辅助信号
/// （放开面板时它也会 true，所以两个信号是「或」的关系，任一成立即显示，
/// 因为两种情况下玩家都在看地图，指引都该出现）。
/// </summary>
public sealed class MapStateProbe
{
    private readonly ManualLogSource _log;
    private Type? _wideMapType;
    private Type? _gmType;
    private bool _typeLooked;

    // 缓存的成员句柄（反射查找很贵，别每帧走）
    private FieldInfo? _fadeGroupField;
    private PropertyInfo? _alphaTotalProp;
    private FieldInfo? _alphaField;
    private FieldInfo? _isPausedField;

    private bool _lastResult;
    private bool _hasLoggedOnce;
    private object? _cachedInstance;

    public MapStateProbe(ManualLogSource log) => _log = log;

    private static Assembly? GameAsm =>
        AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");

    /// <summary>地图当前是否显示。读不到就保守返回 false（不打扰玩家）。</summary>
    public bool IsMapOpen()
    {
        try
        {
            if (!_typeLooked)
            {
                _typeLooked = true;
                _wideMapType = GameAsm?.GetType("InventoryWideMap", false);
                _gmType = GameAsm?.GetType("GameManager", false);
                if (_gmType == null)
                    _log.LogWarning("[map] 找不到 GameManager 类型，追踪指引将不可用");
            }

            // 主判据：游戏暂停 = 玩家在看地图/背包/菜单
            if (ReadPaused() is bool paused && paused) return true;

            if (_wideMapType == null) return false;

            var inst = FindInstance();
            if (inst == null) return false;

            var comp = inst as Component;
            var active = comp?.gameObject.activeInHierarchy ?? false;

            float alpha = float.NaN;
            string fgNote = "null";
            try
            {
                // 真实字段名是小写 fadeGroup，类型 TeamCherry.NestedFadeGroup.NestedFadeGroupBase
                _fadeGroupField ??= _wideMapType.GetField("fadeGroup",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var fg = _fadeGroupField?.GetValue(inst);
                if (fg == null)
                {
                    fgNote = "fadeGroup 为 null";
                }
                else
                {
                    var fgType = fg.GetType();

                    // 优先 AlphaTotal（含父级叠加），退回 alpha 字段
                    _alphaTotalProp ??= fgType.GetProperty("AlphaTotal",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (_alphaTotalProp?.GetValue(fg) is float total)
                    {
                        alpha = total;
                        fgNote = "AlphaTotal";
                    }
                    else
                    {
                        _alphaField ??= fgType.GetField("alpha",
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (_alphaField?.GetValue(fg) is float a)
                        {
                            alpha = a;
                            fgNote = "alpha";
                        }
                        else fgNote = "AlphaTotal/alpha 都读不到";
                    }
                }
            }
            catch (Exception e) { fgNote = "异常 " + e.GetType().Name; }

            // 判定顺序：
            //   1. isPaused（主）—— QuickMap / 背包 / 菜单都会暂停游戏
            //   2. activeInHierarchy（辅）—— 背包大地图打开时也会 true
            //   3. alpha > 0.05（兜底）—— 淡入刚起步只有 0.03，阈值不能设高
            var open = active || (!float.IsNaN(alpha) && alpha > 0.05f);

            // 只在「结果变化」或首帧打日志。这样开一次地图、关一次地图，
            // 日志里就有一对完整对照，能直接看出哪个信号可靠。
            if (!_hasLoggedOnce || open != _lastResult)
            {
                _hasLoggedOnce = true;
                _lastResult = open;
                _log.LogInfo($"[map] open={open} paused={ReadPaused()?.ToString() ?? "?"} " +
                             $"active={active} " +
                             $"alpha={alpha.ToString("0.###")} " +
                             $"fadeGroup={fgNote} obj={comp?.gameObject.name ?? "?"}");
            }

            return open;
        }
        catch (Exception e)
        {
            if (!_hasLoggedOnce)
            {
                _hasLoggedOnce = true;
                _log.LogWarning($"[map] 探测地图状态失败: {e.Message}");
            }
            return false;
        }
    }

    /// <summary>
    /// 找 InventoryWideMap 实例。它是 UI 组件，正常关了地图会 active=false，
    /// FindObjectOfType 默认只找 active 的，所以用 FindObjectsOfTypeAll 兜住。
    /// </summary>
    /// <summary>
    /// 读 GameManager.isPaused。QuickMap / 背包 / 菜单打开时游戏会暂停。
    /// 读不到返回 null（和「未暂停」区分开）。
    /// </summary>
    private bool? ReadPaused()
    {
        try
        {
            if (_gmType == null) return null;
            var inst = _gmType.GetProperty("instance",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            if (inst == null) return null;

            _isPausedField ??= _gmType.GetField("isPaused",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return _isPausedField?.GetValue(inst) is bool b ? b : null;
        }
        catch { return null; }
    }

    private object? FindInstance()
    {
        try
        {
            // 缓存的实例可能已经在换场景时被销毁，判空后再用
            if (_cachedInstance is UnityEngine.Object o && o != null) return _cachedInstance;

            var all = Resources.FindObjectsOfTypeAll(_wideMapType!);
            UnityEngine.Object? fallenBack = null;
            foreach (var x in all)
            {
                if (x is not Component c) continue;
                // 优先当前加载的场景里的；找不到就退回任意一个（地图 UI 常在
                // DontDestroyOnLoad 里，scene.IsValid() 会是 false）
                if (c.gameObject.scene.IsValid())
                {
                    _cachedInstance = x;
                    return x;
                }
                fallenBack ??= x;
            }
            _cachedInstance = fallenBack;
            return fallenBack;
        }
        catch { return null; }
    }
}
