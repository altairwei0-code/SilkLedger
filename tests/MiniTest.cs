using System;
using System.IO;
using System.Linq;
using SilkLedger;

class MiniTest
{
    public static void Run()
    {
        Console.WriteLine("=== MiniJson 解析真实数据 ===");

        // pins.json
        var pins = MiniJson.ParseArrayOfObjects(
            File.ReadAllText("../data/pins.json"));
        Console.WriteLine($"pins.json: {pins.Count} 条");
        var p0 = pins[0];
        Console.WriteLine($"  样例 id={MiniJson.Str(p0,"id")} kind={MiniJson.Str(p0,"kind")} " +
                          $"zone={MiniJson.Str(p0,"zone")} x={MiniJson.Num(p0,"x")}");

        // route.json
        var route = MiniJson.ParseArrayOfObjects(
            File.ReadAllText("../data/route.json"));
        Console.WriteLine($"route.json: {route.Count} 步");
        foreach (var r in route.Take(3))
            Console.WriteLine($"  step={MiniJson.Num(r,"step")} name={MiniJson.Str(r,"name")} field={MiniJson.Str(r,"field")}");

        // pins_unlocated.json 现在带原因
        var unlocated = MiniJson.ParseArrayOfObjects(
            File.ReadAllText("../data/pins_unlocated.json"));
        Console.WriteLine($"pins_unlocated.json: {unlocated.Count} 条");
        foreach (var u in unlocated)
            Console.WriteLine($"  {MiniJson.Str(u, "id")}: {MiniJson.Str(u, "reason").Substring(0, 20)}…");

        // scene_zones.json 是对象不是数组，用 System.Text.Json 校验
        using (var doc = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText("../data/scene_zones.json")))
        {
            var n = doc.RootElement.EnumerateObject().Count();
            Console.WriteLine($"scene_zones.json: {n} 个场景");
            Console.WriteLine($"  Dock_01 → {doc.RootElement.GetProperty("dock_01").GetString()}");
            Console.WriteLine($"  Room_Forge → {doc.RootElement.GetProperty("room_forge").GetString()}");
        }

        // quest_rewards.json
        using (var doc = System.Text.Json.JsonDocument.Parse(
                   File.ReadAllText("../data/quest_rewards.json")))
        {
            var n = doc.RootElement.EnumerateObject().Count();
            Console.WriteLine($"quest_rewards.json: {n} 条任务奖励");
        }

        // 边界：空数组 / 转义 / 负数 / 科学计数法
        // learned_abilities.json 是运行时写的，格式必须能被自己读回
        var learned = MiniJson.ParseArrayOfObjects(
            "[{\"field\":\"hasThreadSphere\",\"label\":\"丝球\",\"scene\":\"Slab_10b\"," +
            "\"zone\":\"THE_SLAB\",\"zoneName\":\"寂石监狱\"}]");
        Console.WriteLine($"learned 回读: {learned.Count} 条，" +
                          $"{MiniJson.Str(learned[0], "label")} @ {MiniJson.Str(learned[0], "scene")}");

        var t1 = MiniJson.ParseArrayOfObjects("[]");
        Console.WriteLine($"空数组: {t1.Count} (应为 0)");

        var t2 = MiniJson.ParseArrayOfObjects(
            "[{\"a\":\"引号\\\"测试\",\"b\":-3.5,\"c\":\"换行\\n行\"}]");
        Console.WriteLine($"转义测试: {MiniJson.Str(t2[0],"a")} | b={MiniJson.Num(t2[0],"b")} | c={MiniJson.Str(t2[0],"c").Replace("\n","\\n")}");

        var t3 = MiniJson.ParseArrayOfObjects("[{\"n\":1e3}]");
        Console.WriteLine($"科学计数法: {MiniJson.Num(t3[0],"n")} (应为 1000)");

        // 校验数量：61 个工具 + 19 遗物，工具位 65 个里还剩 4 个没位置
        int toolCnt = pins.Count(x => MiniJson.Str(x, "kind") == "Tool");
        int relicCnt = pins.Count(x => MiniJson.Str(x, "kind") == "Relic");
        Console.WriteLine($"pins 分类: Tool={toolCnt} Relic={relicCnt}");

        bool ok = pins.Count == 80 && route.Count == 16 && toolCnt == 61 && relicCnt == 19
                  && learned.Count == 1
                  && MiniJson.Str(learned[0], "label") == "丝球"
                  && t1.Count == 0 && Math.Abs(MiniJson.Num(t2[0],"b") + 3.5f) < 1e-6
                  && Math.Abs(MiniJson.Num(t3[0],"n") - 1000f) < 1e-3;

        Console.WriteLine(ok ? "PASS 全部通过" : "FAIL 有断言失败");
    }
}
