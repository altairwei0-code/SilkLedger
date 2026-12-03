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
    private PropertyInfo? _fadeGroupProp;
    private FieldInfo? _currentAlphaField;

    private bool _loggedSample;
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

            var active = (inst as Component)?.gameObject.activeInHierarchy ?? false;

            float alpha = -1f;
            try
            {
                _fadeGroupProp ??= _wideMapType.GetProperty("FadeGroup",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                var fg = _fadeGroupProp?.GetValue(inst);
                if (fg != null)
                {
                    _currentAlphaField ??= fg.GetType().GetField("currentAlpha",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (_currentAlphaField?.GetValue(fg) is float a) alpha = a;
                }
            }
            catch { }

            // 首次采样打日志，方便对照真实表现调阈值
            if (!_loggedSample)
            {
                _loggedSample = true;
                _log.LogInfo($"[map] 首次采样 active={active} alpha={alpha:0.###} " +
                             $"(这个值在关地图时应该是 false/0)");
            }

            return active || alpha > 0.3f;
        }
        catch (Exception e)
        {
            if (!_loggedSample)
            {
                _loggedSample = true;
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
            // 缓存的实例可能已经在换场景时被销毁，简单校验一下
            if (_cachedInstance is UnityEngine.Object o && o != null) return _cachedInstance;

            var all = Resources.FindObjectsOfTypeAll(_wideMapType!);
            foreach (var x in all)
            {
                if (x is Component c && c.gameObject.scene.IsValid())
                {
                    _cachedInstance = x;
                    return x;
                }
            }
            _cachedInstance = null;
            return null;
        }
        catch { return null; }
    }
}
