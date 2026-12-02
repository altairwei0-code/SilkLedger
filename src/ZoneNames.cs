using System;
using System.Collections.Generic;

namespace SilkLedger;

/// <summary>
/// MapZone 枚举值 → 游戏内中文区域名。
/// 来源：Assembly-CSharp 的 MapZone 枚举（42 项），中文名对应游戏内区域标题。
/// 未列出的枚举值会原样显示，不会崩。
/// </summary>
public static class ZoneNames
{
    private static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PATH_OF_BONE"]       = "骨之径",
        ["GREYMOOR"]           = "灰沼",
        ["SHELLWOOD_THICKET"]  = "壳木林",
        ["RED_CORAL_GORGE"]    = "赤珊瑚峡谷",
        ["CITY_OF_SONG"]       = "咏歌之城",
        ["THE_SLAB"]           = "寂石监狱",
        ["GLOOM"]              = "幽暗教区",
        ["DUSTPENS"]           = "尘牢",
        ["BELLTOWN"]           = "钟镇",
        ["HUNTERS_NEST"]       = "猎者巢穴",
        ["BONETOWN"]           = "骨镇",
        ["MOSS_CAVE"]          = "苔穴",
        ["PHARLOOM_BAY"]       = "法露姆湾",
        ["DOCKS"]              = "深坞",
        ["WILDS"]              = "远野",
        ["WEAVER_SHRINE"]      = "织巢",
        ["BONECHURCH"]         = "骨教堂",
        ["MOSSTOWN"]           = "苔镇",
        ["LIBRARY"]            = "藏书阁",
        ["CLOVER"]             = "三叶原",
        ["UNDERSTORE"]         = "下层仓库",
        ["COG_CORE"]           = "齿轮核心",
        ["PEAK"]               = "尖峰",
        ["DUST_MAZE"]          = "尘之迷宫",
        ["WARD"]               = "守护院",
        ["HANG"]               = "绞刑场",
        ["ARBORIUM"]           = "树园",
        ["CRADLE"]             = "摇篮",
        ["PILGRIMS_REST"]      = "朝圣者憩所",
        ["HALFWAY_HOUSE"]      = "中途之家",
        ["JUDGE_STEPS"]        = "判官阶梯",
        ["MEMORY"]             = "记忆",
        ["CRAWLSPACE"]         = "爬行巢",
        ["WISP"]               = "鬼火原",
        ["SWAMP"]              = "沼泽",
        ["ABYSS"]              = "深渊",
        ["AQUEDUCT"]           = "引水渠",
        ["SURFACE"]            = "地表",
        ["FRONT_GATE"]         = "前门",
        ["CORAL_CAVERNS"]      = "珊瑚洞窟",
        ["TEST_AREA"]          = "测试区",
        ["NONE"]               = "未知区域",
    };

    /// <summary>枚举值转中文；查不到原样返回。</summary>
    public static string Of(string? zone)
    {
        if (string.IsNullOrWhiteSpace(zone)) return "未知区域";
        return Map.TryGetValue(zone, out var v) ? v : zone;
    }

    /// <summary>场景名前缀 → 区域枚举。游戏自己查不到时的兜底。</summary>
    private static readonly (string Prefix, string Zone)[] ScenePrefixes =
    {
        ("Bone_East", "PATH_OF_BONE"),
        ("Abandoned",  "BONETOWN"),
        ("Aqueduct",   "AQUEDUCT"),
        ("Arborium",   "ARBORIUM"),
        ("Aspid",      "SHELLWOOD_THICKET"),
        ("Ant",        "HUNTERS_NEST"),
        ("Bell",       "BELLTOWN"),
        ("Bone",       "PATH_OF_BONE"),
        ("Clover",     "CLOVER"),
        ("Cog",        "COG_CORE"),
        ("Coral",      "RED_CORAL_GORGE"),
        ("Cradle",     "CRADLE"),
        ("Crawl",      "CRAWLSPACE"),
        ("Dock",       "DOCKS"),
        ("Dust",       "DUSTPENS"),
        ("Gloom",      "GLOOM"),
        ("Greymoor",   "GREYMOOR"),
        ("Hang",       "HANG"),
        ("Judge",      "JUDGE_STEPS"),
        ("Library",    "LIBRARY"),
        ("Memory",     "MEMORY"),
        ("Moss",       "MOSS_CAVE"),
        ("Peak",       "PEAK"),
        ("Shadow",     "SWAMP"),
        ("Shellwood",  "SHELLWOOD_THICKET"),
        ("Slab",       "THE_SLAB"),
        ("Song",       "CITY_OF_SONG"),
        ("Tut",        "PATH_OF_BONE"),
        ("Under",      "UNDERSTORE"),
        ("Ward",       "WARD"),
        ("Weave",      "WEAVER_SHRINE"),
        ("Wilds",      "WILDS"),
        ("Wisp",       "WISP"),
        ("Abyss",      "ABYSS"),
    };

    /// <summary>从场景名推断区域枚举；推断不出就返回场景名本身。</summary>
    public static string FromScene(string scene)
    {
        foreach (var (prefix, zone) in ScenePrefixes)
            if (scene.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return zone;
        return scene;
    }
}
