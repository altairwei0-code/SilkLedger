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

        // 边界：空数组 / 转义 / 负数 / 科学计数法
        var t1 = MiniJson.ParseArrayOfObjects("[]");
        Console.WriteLine($"空数组: {t1.Count} (应为 0)");

        var t2 = MiniJson.ParseArrayOfObjects(
            "[{\"a\":\"引号\\\"测试\",\"b\":-3.5,\"c\":\"换行\\n行\"}]");
        Console.WriteLine($"转义测试: {MiniJson.Str(t2[0],"a")} | b={MiniJson.Num(t2[0],"b")} | c={MiniJson.Str(t2[0],"c").Replace("\n","\\n")}");

        var t3 = MiniJson.ParseArrayOfObjects("[{\"n\":1e3}]");
        Console.WriteLine($"科学计数法: {MiniJson.Num(t3[0],"n")} (应为 1000)");

        // 校验数量
        int toolCnt = pins.Count(x => MiniJson.Str(x,"kind") == "Tool");
        int relicCnt = pins.Count(x => MiniJson.Str(x,"kind") == "Relic");
        Console.WriteLine($"pins 分类: Tool={toolCnt} Relic={relicCnt}");

        bool ok = pins.Count == 55 && route.Count == 14 && toolCnt == 36 && relicCnt == 19
                  && t1.Count == 0 && Math.Abs(MiniJson.Num(t2[0],"b") + 3.5f) < 1e-6
                  && Math.Abs(MiniJson.Num(t3[0],"n") - 1000f) < 1e-3;

        Console.WriteLine(ok ? "PASS 全部通过" : "FAIL 有断言失败");
    }
}
