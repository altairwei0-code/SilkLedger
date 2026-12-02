using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx.Logging;

namespace SilkLedger;

/// <summary>
/// 物品位置索引：把 data/pins.json 读进来，回答"某个物品在哪、属于哪个区域"。
/// 这是一个极简 JSON 解析器 + 索引，不依赖游戏的 Newtonsoft，避免版本冲突。
/// </summary>
public sealed class PinIndex
{
    public sealed class Pin
    {
        public string Id = "";
        public string Kind = "";
        public string Scene = "";
        public string Zone = "";
        public float X, Y;
    }

    private readonly List<Pin> _pins = new();
    private readonly Dictionary<string, Pin> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Pin> _byNorm = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _pins.Count;

    /// <summary>归一化：去掉空格、下划线、连字符并统一小写，用于容错匹配。</summary>
    private static string Norm(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    public static PinIndex? Load(string path, ManualLogSource log)
    {
        if (!File.Exists(path))
        {
            log.LogWarning($"[pins] 找不到 {path}");
            return null;
        }

        try
        {
            var text = File.ReadAllText(path);
            var idx = new PinIndex();
            foreach (var obj in MiniJson.ParseArrayOfObjects(text))
            {
                var p = new Pin
                {
                    Id = MiniJson.Str(obj, "id"),
                    Kind = MiniJson.Str(obj, "kind"),
                    Scene = MiniJson.Str(obj, "scene"),
                    Zone = MiniJson.Str(obj, "zone"),
                    X = MiniJson.Num(obj, "x"),
                    Y = MiniJson.Num(obj, "y"),
                };
                if (string.IsNullOrWhiteSpace(p.Id)) continue;
                idx._pins.Add(p);
                idx._byId[p.Id] = p;
                var n = Norm(p.Id);
                if (n.Length > 0) idx._byNorm[n] = p;
            }
            log.LogInfo($"[pins] 载入 {idx._pins.Count} 条物品位置");
            return idx;
        }
        catch (Exception e)
        {
            log.LogError($"[pins] 解析失败: {e.Message}");
            return null;
        }
    }

    /// <summary>按 ID 查；精确失败则用归一化名再试一次。</summary>
    public Pin? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (_byId.TryGetValue(id, out var p)) return p;
        var n = Norm(id);
        return n.Length > 0 && _byNorm.TryGetValue(n, out var p2) ? p2 : null;
    }

    /// <summary>某个区域内的所有物品位置。</summary>
    public IEnumerable<Pin> InZone(string zone) =>
        _pins.Where(p => string.Equals(p.Zone, zone, StringComparison.OrdinalIgnoreCase));

    /// <summary>按区域分组（用于"每区还缺什么"）。</summary>
    public Dictionary<string, List<Pin>> ByZone() =>
        _pins.GroupBy(p => p.Zone)
             .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// 极简 JSON 解析。只做本插件需要的那点事：
/// 把一个"对象数组"解析成 List&lt;Dictionary&lt;string, object&gt;&gt;。
/// 够用就行，不追求完整实现。
/// </summary>
internal static class MiniJson
{
    public static List<Dictionary<string, object>> ParseArrayOfObjects(string json)
    {
        var result = new List<Dictionary<string, object>>();
        var i = 0;
        SkipWs(json, ref i);
        if (i >= json.Length || json[i] != '[') return result;
        i++;

        while (i < json.Length)
        {
            SkipWs(json, ref i);
            if (i >= json.Length) break;
            if (json[i] == ']') break;
            if (json[i] == ',') { i++; continue; }
            if (json[i] == '{')
            {
                result.Add(ParseObject(json, ref i));
                continue;
            }
            i++;
        }
        return result;
    }

    private static Dictionary<string, object> ParseObject(string s, ref int i)
    {
        var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        i++; // 跳过 {
        while (i < s.Length)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) break;
            if (s[i] == '}') { i++; break; }
            if (s[i] == ',') { i++; continue; }

            var key = ParseString(s, ref i);
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ':') i++;
            SkipWs(s, ref i);

            object val;
            if (i < s.Length && s[i] == '"') val = ParseString(s, ref i);
            else if (i < s.Length && (s[i] == '{')) val = ParseObject(s, ref i);
            else if (i < s.Length && (s[i] == '[')) val = ParseArray(s, ref i);
            else val = ParseScalar(s, ref i);

            if (key != null) d[key] = val;
        }
        return d;
    }

    private static List<object> ParseArray(string s, ref int i)
    {
        var list = new List<object>();
        i++;
        while (i < s.Length)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) break;
            if (s[i] == ']') { i++; break; }
            if (s[i] == ',') { i++; continue; }
            if (s[i] == '"') list.Add(ParseString(s, ref i));
            else if (s[i] == '{') list.Add(ParseObject(s, ref i));
            else list.Add(ParseScalar(s, ref i));
        }
        return list;
    }

    private static string ParseString(string s, ref int i)
    {
        var sb = new StringBuilder();
        i++; // 跳过开引号
        while (i < s.Length)
        {
            var c = s[i++];
            if (c == '"') break;
            if (c == '\\' && i < s.Length)
            {
                var e = s[i++];
                sb.Append(e switch
                {
                    'n' => '\n', 'r' => '\r', 't' => '\t',
                    'b' => '\b', 'f' => '\f',
                    '"' => '"', '\\' => '\\', '/' => '/',
                    'u' => ParseUnicode(s, ref i),
                    _ => e
                });
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static char ParseUnicode(string s, ref int i)
    {
        if (i + 4 > s.Length) return '?';
        var hex = s.Substring(i, 4);
        i += 4;
        return ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
            null, out var code) ? (char)code : '?';
    }

    private static object ParseScalar(string s, ref int i)
    {
        var start = i;
        while (i < s.Length && s[i] != ',' && s[i] != '}' && s[i] != ']') i++;
        var raw = s.Substring(start, i - start).Trim();

        if (raw == "null") return null!;
        if (raw == "true") return true;
        if (raw == "false") return false;
        if (float.TryParse(raw, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var f))
            return f;
        return raw;
    }

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    public static string Str(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out var v) ? v as string ?? "" : "";

    public static float Num(Dictionary<string, object> d, string key) =>
        d.TryGetValue(key, out var v) && v is float f ? f : 0f;
}
