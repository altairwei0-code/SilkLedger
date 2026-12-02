using System;
using System.Collections.Generic;
using System.Text;

namespace SilkLedger;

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
