using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace SilkLedger;

/// <summary>
/// 判断「玩家是不是正开着地图」。
///
/// 为什么要这个：主人要求追踪指引只在看地图时出现，平时不能破坏沉浸感。
///
/// 游戏里管地图 UI 的是 InventoryWideMap（有 fadeGroup，带 currentAlpha）。
/// 但它的显隐方式不确定——可能是对象 active，也可能是 alpha 渐隐。
/// 所以这里同时看几个信号，任一成立就认为地图开着：
///   1. InventoryWideMap 实例存在且 activeInHierarchy
///   2. 它的 fadeGroup.currentAlpha 明显大于 0
///
/// 第一次探测会把实际值打进日志，方便对照游戏里的真实表现校正阈值。
/// </summary>
public sealed class MapStateProbe
{
    private readonly ManualLogSource _log;
    private Type? _wideMapType;
    private bool _typeLooked;

    // 缓存的成员句柄（反射查找很贵，别每帧走）
    private FieldInfo? _fadeGroupField;
    private PropertyInfo? _alphaTotalProp;
    private FieldInfo? _alphaField;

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
                if (_wideMapType == null)
                    _log.LogWarning("[map] 找不到 InventoryWideMap 类型，追踪指引将不可用");
            }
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

            // 两个信号（实测：开地图 active 立刻为 true，alpha 从 0 淡入到 1）
            //   active 是主判据，实测开关地图时准确翻转
            //   alpha 只作兜底，阈值取 0.05 —— 淡入刚起步时只有 0.03 左右，
            //   设 0.3 会把刚打开的几帧判成「关着」
            var open = active || (!float.IsNaN(alpha) && alpha > 0.05f);

            // 只在「结果变化」或首帧打日志。这样开一次地图、关一次地图，
            // 日志里就有一对完整对照，能直接看出哪个信号可靠。
            if (!_hasLoggedOnce || open != _lastResult)
            {
                _hasLoggedOnce = true;
                _lastResult = open;
                _log.LogInfo($"[map] open={open} | active={active} " +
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
