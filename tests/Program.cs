using System;
using SilkLedger;

class P
{
    static int Main()
    {
        // 模拟 GameSnapshot.ToJson 的完整结构
        var w = new JsonWriter();
        w.BeginObject();
        w.Prop("scene", "Dock_01").Prop("zone", "DOCKS").Prop("zoneName", "深坞");
        w.Prop("health", 5).Prop("maxHealth", 5);
        w.Prop("geo", 281).Prop("completionPercent", 10);
        w.Prop("playTimeSeconds", 12133L);
        w.Prop("nextAbility", "攀墙跃");
        w.Key("nextStep").BeginObject();
        w.Prop("step", 4).Prop("name", "攀墙跃").Prop("zone", "DOCKS")
         .Prop("zoneName", "深坞").Prop("hint", "深坞或寂石监狱一带");
        w.EndObject();
        w.Key("abilities").BeginArray();
        foreach (var (f, l, o) in new[]{("hasNeedleThrow","丝线投掷",true),("hasWalljump","攀墙跃",false)})
        {
            w.BeginObject();
            w.Prop("field", f).Prop("label", l).Prop("owned", o);
            w.EndObject();
        }
        w.EndArray();
        w.Key("tools").BeginObject();
        w.Prop("owned", 6).Prop("total", 65);
        w.Key("items").BeginArray();
        w.BeginObject();
        w.Prop("id", "Silk Snare").Prop("name", "丝之矛").Prop("owned", true);
        w.EndObject();
        w.EndArray();
        w.EndObject();
        w.Key("zones").BeginArray();
        w.BeginObject();
        w.Prop("zone","DOCKS").Prop("name","深坞").Prop("total",2).Prop("owned",1).Prop("isCurrent",true);
        w.Key("missing").BeginArray();
        w.BeginObject();
        w.Prop("name", "White Ring").Prop("id", "White Ring").Prop("scene", "Weave_03");
        w.EndObject();
        w.EndArray();
        w.EndObject();
        w.EndArray();
        w.Prop("catalogFailures", 0).Prop("unmappedItems", 23);
        w.EndObject();

        var json = w.ToString();
        Console.WriteLine(json);
        Console.WriteLine();

        // 用 System.Text.Json 校验是否合法
        MiniTest.Run();
        Console.WriteLine();
        TrackerTest.Run();
        Console.WriteLine();
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            Console.WriteLine("PASS 解析成功");
            Console.WriteLine($"  zoneName={root.GetProperty("zoneName")}");
            Console.WriteLine($"  abilities[0].label={root.GetProperty("abilities")[0].GetProperty("label")}");
            Console.WriteLine($"  zones[0].missing[0].name=" +
                $"{root.GetProperty("zones")[0].GetProperty("missing")[0].GetProperty("name")}");
            Console.WriteLine($"  tools.items[0].name={root.GetProperty("tools").GetProperty("items")[0].GetProperty("name")}");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("FAIL 解析失败: " + e.Message);
            return 1;
        }
    }
}
