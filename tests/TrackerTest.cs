using System;
using SilkLedger;
using UnityEngine;

/// <summary>
/// Tracker 的纯逻辑测试。不需要游戏。
///
/// 用 tests/UnityShim.cs 提供的 Vector2 / Mathf 替身，
/// 直接编译 module/src/Tracker.cs 本身来跑——测的是真代码，不是复制品。
/// </summary>
class TrackerTest
{
    private static int _pass, _fail;

    public static void Run()
    {
        Console.WriteLine("=== Tracker 方向 / 距离 ===");

        // ---- 八方向：目标相对玩家 ----
        // 屏幕坐标 y 向上为正，所以 dy>0 是「上」
        Check("正右", 100f, 0f, "→", "正右");
        Check("右上", 100f, 100f, "↗", "右上");
        Check("正上", 0f, 100f, "↑", "正上");
        Check("左上", -100f, 100f, "↖", "左上");
        Check("正左", -100f, 0f, "←", "正左");
        Check("左下", -100f, -100f, "↙", "左下");
        Check("正下", 0f, -100f, "↓", "正下");
        Check("右下", 100f, -100f, "↘", "右下");

        // ---- 距离 ----
        var r = Tracker.Compute("S", "Z", new Vector2(30f, 40f), new Vector2(0f, 0f), "S", "Z", "区域");
        Near("3-4-5 距离", r.Distance, 50f);

        // ---- 高度差：8 米以内不提示 ----
        var low = Tracker.Compute("S", "Z", new Vector2(0f, 5f), new Vector2(0f, 0f), "S", "Z", "区域");
        AssertTrue("高度差 <8 不提示", low.Height == "");

        var high = Tracker.Compute("S", "Z", new Vector2(0f, 50f), new Vector2(0f, 0f), "S", "Z", "区域");
        AssertTrue("高度差 >8 提示「高」", high.Height.StartsWith("高"));
        AssertTrue("高度差具体数值", high.Height.Contains("50"));

        var below = Tracker.Compute("S", "Z", new Vector2(0f, -50f), new Vector2(0f, 0f), "S", "Z", "区域");
        AssertTrue("高度差 <0 提示「低」", below.Height.StartsWith("低"));

        // ---- 同场景判定 ----
        var same = Tracker.Compute("Dock_01", "DOCKS", new Vector2(10f, 10f),
                                   new Vector2(0f, 0f), "dock_01", "DOCKS", "深坞");
        AssertTrue("场景名大小写不敏感", same.SameScene);

        // ---- 同区域不同房间 ----
        var cross = Tracker.Compute("Dock_02b", "DOCKS", new Vector2(0f, 0f),
                                    new Vector2(0f, 0f), "Dock_01", "DOCKS", "深坞");
        AssertTrue("跨房间不算 SameScene", !cross.SameScene);
        AssertTrue("跨房间算 SameZone", cross.SameZone);
        AssertTrue("跨房间不给距离", cross.Distance == 0f);

        var desc = Tracker.Describe(cross, "深坞");
        AssertTrue("同区域文案", desc.Contains("同区域"));

        // ---- 跨区域 ----
        var far = Tracker.Compute("Weave_14", "WEAVER_SHRINE", new Vector2(0f, 0f),
                                  new Vector2(0f, 0f), "Dock_01", "DOCKS", "织巢");
        AssertTrue("跨区域不算 SameZone", !far.SameZone);
        var farDesc = Tracker.Describe(far, "织巢");
        AssertTrue("跨区域文案含区域名", farDesc.Contains("织巢"));
        AssertTrue("跨区域不显示同区域提示", !farDesc.Contains("同区域"));

        // ---- 玩家位置未知 ----
        var noPlayer = Tracker.Compute("S", "Z", new Vector2(10f, 10f), null, "S", "Z", "区域");
        AssertTrue("没有玩家位置时不判 SameScene", !noPlayer.SameScene);

        // ---- 坐标为 0 的边界 ----
        var zero = Tracker.Compute("S", "Z", new Vector2(0f, 0f), new Vector2(0f, 0f), "S", "Z", "区域");
        AssertTrue("重合时用 • 标记", zero.Arrow == "•");
        AssertTrue("重合时方位是脚下", zero.Compass == "脚下");
        Near("重合时距离为 0", zero.Distance, 0f);

        Console.WriteLine($"  Tracker: {_pass} 通过 / {_fail} 失败");
        SceneGraphTest();
    }

    /// <summary>用真实的 data/scene_graph.json 测 BFS。</summary>
    private static void SceneGraphTest()
    {
        Console.WriteLine("=== SceneGraph 寻路（真实数据）===");
        try
        {
            var g = SceneGraph.Load("../data/scene_graph.json", new BepInEx.Logging.ManualLogSource("t"));
            if (g == null) { AssertTrue("能载入 scene_graph.json", false); return; }

            AssertTrue($"场景数合理（实际 {g.NodeCount}）", g.NodeCount > 500);

            // Dock_01 与 Bone_01 已知连通（子代理验证过）
            var hop = g.NextStep("Dock_01", "Bone_01");
            AssertTrue($"Dock_01→Bone_01 有下一跳（{hop}）", hop != null);
            AssertTrue("下一跳不是自己", hop != "Dock_01");

            // 同场景应该返回 null（不需要走）
            AssertTrue("同场景无下一跳", g.NextStep("Dock_01", "Dock_01") == null);

            // 大小写不敏感
            var lower = g.NextStep("dock_01", "bone_01");
            AssertTrue("场景名大小写不敏感", lower == hop);

            // 不存在的场景返回 null
            AssertTrue("不存在的场景返回 null", g.NextStep("Dock_01", "NoSuchScene") == null);

            // 邻居必须双向（图是无向的）
            var a = g.NextStep("Bonetown", "Bone_01");
            var b = g.NextStep("Bone_01", "Bonetown");
            AssertTrue($"双向可达（{a} / {b}）", a != null && b != null);
        }
        catch (Exception e)
        {
            AssertTrue($"SceneGraph 测试抛异常: {e.Message}", false);
        }
        Console.WriteLine($"  合计: {_pass} 通过 / {_fail} 失败");
    }

    private static void Check(string name, float dx, float dy, string arrow, string compass)
    {
        var r = Tracker.Compute("S", "Z", new Vector2(dx, dy), new Vector2(0f, 0f), "S", "Z", "区域");
        AssertTrue($"{name} 箭头 = {arrow}（实际 {r.Arrow}）", r.Arrow == arrow);
        AssertTrue($"{name} 方位 = {compass}（实际 {r.Compass}）", r.Compass == compass);
    }

    private static void Near(string name, float actual, float expected)
    {
        var ok = Math.Abs(actual - expected) < 0.01f;
        if (ok) { _pass++; return; }
        _fail++;
        Console.WriteLine($"  FAIL {name}: {actual} != {expected}");
    }

    private static void AssertTrue(string name, bool cond)
    {
        if (cond) { _pass++; return; }
        _fail++;
        Console.WriteLine($"  FAIL {name}");
    }
}
