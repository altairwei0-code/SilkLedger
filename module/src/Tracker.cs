using System;
using UnityEngine;

namespace SilkLedger;

/// <summary>
/// 位置追踪：算「我离选中物品有多远、往哪走」。
///
/// 只在同一个场景里算直线距离——跨场景算不了，那种情况只能靠场景路由。
/// 坐标参考系已核实：pins.json 的 x/y 就是场景局部坐标，
/// 实测 Silk Snare 标注值和场景 Transform 误差 0.004。
/// </summary>
public static class Tracker
{
    /// <summary>追踪结果。SameScene=false 时只有 Distance 以外的信息有意义。</summary>
    public sealed class Result
    {
        public bool SameScene;
        /// <summary>目标和自己同区域但不同房间（深坞里 Dock_01 vs Dock_02b）。</summary>
        public bool SameZone;
        /// <summary>目标在别的区域时的区域中文名。</summary>
        public string OtherZone = "";
        public float Distance;
        public float Dx, Dy;
        /// <summary>八方向箭头，如 "↘"</summary>
        public string Arrow = "";
        /// <summary>中文方位，如 "右下"</summary>
        public string Compass = "";
        /// <summary>高度差描述，如 "低 12m"</summary>
        public string Height = "";
    }

    // 1 格 ≈ 1 米（游戏内单位换算，只用于显示，不做逻辑判断）
    private const float UnitsPerMeter = 1f;

    public static Result Compute(PinIndex.Pin pin, Vector2? player, string currentScene,
                                 string currentZone, string targetZoneName)
        => Compute(pin.Scene, pin.Zone, new Vector2(pin.X, pin.Y), player,
                   currentScene, currentZone, targetZoneName);

    /// <summary>
    /// 不依赖 PinIndex 的重载，方便单元测试（测试项目没有 PinIndex 的依赖）。
    /// </summary>
    public static Result Compute(string targetScene, string targetZone,
                                 Vector2 targetPos, Vector2? player,
                                 string currentScene, string currentZone,
                                 string targetZoneName)
    {
        var r = new Result();

        var sameScene = !string.IsNullOrEmpty(currentScene)
                        && string.Equals(targetScene, currentScene, StringComparison.OrdinalIgnoreCase);

        // 跨房间但同区域：比如人站在 Dock_01，燧石板在 Dock_02b，两者都是深坞。
        // 这种情况算不了直线距离（不同场景坐标系不通用），但要说清「就在这个区域」。
        var sameZone = !string.IsNullOrEmpty(currentZone)
                       && string.Equals(targetZone, currentZone, StringComparison.OrdinalIgnoreCase);
        r.SameZone = sameZone;
        r.OtherZone = targetZoneName;

        if (!sameScene || player == null)
        {
            r.SameScene = false;
            return r;
        }

        r.SameScene = true;
        r.Dx = targetPos.x - player.Value.x;
        r.Dy = targetPos.y - player.Value.y;
        r.Distance = Mathf.Sqrt(r.Dx * r.Dx + r.Dy * r.Dy) / UnitsPerMeter;

        r.Arrow = ArrowOf(r.Dx, r.Dy);
        r.Compass = CompassOf(r.Dx, r.Dy);

        // 垂直差：超过 8 米才提，否则同层说不说都行
        var dyM = Mathf.Abs(r.Dy) / UnitsPerMeter;
        r.Height = dyM < 8f ? "" : (r.Dy > 0 ? $"高 {dyM:0}m" : $"低 {dyM:0}m");

        return r;
    }

    /// <summary>
    /// 八方向箭头。阈值用 atan2 分扇区，避免「明明在正右方却显示右上」。
    /// 屏幕坐标 y 向上为正，所以 dy>0 是「上」。
    /// </summary>
    private static string ArrowOf(float dx, float dy)
    {
        if (dx == 0 && dy == 0) return "•";

        var deg = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;   // -180..180
        if (deg < 0) deg += 360f;                        // 0..360

        // 每 45° 一档，0° 是正右
        var sector = (int)Mathf.Floor((deg + 22.5f) / 45f) % 8;
        return sector switch
        {
            0 => "→",
            1 => "↗",
            2 => "↑",
            3 => "↖",
            4 => "←",
            5 => "↙",
            6 => "↓",
            _ => "↘",
        };
    }

    private static string CompassOf(float dx, float dy)
    {
        if (dx == 0 && dy == 0) return "脚下";

        var deg = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
        if (deg < 0) deg += 360f;
        var sector = (int)Mathf.Floor((deg + 22.5f) / 45f) % 8;

        return sector switch
        {
            0 => "正右",
            1 => "右上",
            2 => "正上",
            3 => "左上",
            4 => "正左",
            5 => "左下",
            6 => "正下",
            _ => "右下",
        };
    }

    /// <summary>
    /// 场景图里的下一跳。跨房间时告诉玩家「先往哪去」。
    /// 返回 null 表示算不出来（没图，或两点不连通）。
    /// </summary>
    public static string? NextHop(SceneGraph? graph, string from, string to)
    {
        if (graph == null) return null;
        if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return null;
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) return null;
        return graph.NextStep(from, to);
    }

    /// <summary>一行文字，直接丢给面板。不相同时说明「不在同一场景」。</summary>
    public static string Describe(Result r, string targetZoneName)
    {
        if (!r.SameScene)
        {
            // 同区域不同房间：这才是「深坞里但不在这个房间」的常见情况
            if (r.SameZone)
                return "同区域，换房间找";

            return string.IsNullOrEmpty(targetZoneName)
                ? "不在此场景"
                : $"在{targetZoneName}";
        }

        var parts = new System.Collections.Generic.List<string>
        {
            $"{r.Arrow} {r.Compass} {r.Distance:0}m"
        };
        if (!string.IsNullOrEmpty(r.Height)) parts.Add(r.Height);
        return string.Join("，", parts);
    }
}
