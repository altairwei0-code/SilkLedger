using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SilkLedger;

/// <summary>
/// 解析 data/map_transform.json。
///
/// 格式是「对象 + 每项带数组」，和 MiniJson 支持的「对象数组」不同，
/// 所以单独写一个最小解析器。只认这个文件用到的结构：
///
///   {
///     "_globalScale": [0.016428, 0.016428],
///     "Bone_12": { "pos": [-396.27, 56.15], "scale": [0.0164, 0.0164], ... },
///     ...
///   }
///
/// 其它字段（center / draw / sceneSize / artSize）忽略。
/// </summary>
internal static class MapTransformParser
{
    public static bool TryParse(string json,
                                Dictionary<string, QuickMapMarker.SceneXform> outMap,
                                out float globalScale)
    {
        globalScale = 0f;
        try
        {
            int i = 0;
            SkipWs(json, ref i);
            if (i >= json.Length || json[i] != '{') return false;
            i++;

            while (i < json.Length)
            {
                SkipWs(json, ref i);
                if (i >= json.Length) break;
                if (json[i] == '}') break;
                if (json[i] == ',') { i++; continue; }
                if (json[i] != '"') { i++; continue; }

                var key = ReadString(json, ref i);
                SkipWs(json, ref i);
                if (i < json.Length && json[i] == ':') i++;
                SkipWs(json, ref i);

                if (key == "_globalScale")
                {
                    var arr = ReadNumberArray(json, ref i);
                    foreach (var v in arr) { globalScale = v; break; }
                    continue;
                }

                // 其它下划线开头的元数据跳过
                if (key.Length > 0 && key[0] == '_')
                {
                    SkipValue(json, ref i);
                    continue;
                }

                if (i < json.Length && json[i] == '{')
                {
                    var obj = ReadFlatObject(json, ref i);
                    if (obj.TryGetValue("pos", out var pos) && pos.Count >= 2
                        && obj.TryGetValue("scale", out var sc) && sc.Count >= 2)
                    {
                        outMap[key] = new QuickMapMarker.SceneXform
                        {
                            Px = pos[0], Py = pos[1],
                            Sx = sc[0], Sy = sc[1],
                        };
                    }
                }
                else SkipValue(json, ref i);
            }
            return outMap.Count > 0;
        }
        catch { return false; }
    }

    // ---------- 最小 JSON 处理 ----------

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    private static void SkipValue(string s, ref int i)
    {
        SkipWs(s, ref i);
        if (i >= s.Length) return;

        if (s[i] == '"') { ReadString(s, ref i); return; }

        if (s[i] == '{' || s[i] == '[')
        {
            var open = s[i];
            var close = open == '{' ? '}' : ']';
            int depth = 0;
            while (i < s.Length)
            {
                var c = s[i];
                if (c == '"') { ReadString(s, ref i); continue; }
                if (c == open) depth++;
                else if (c == close)
                {
                    depth--;
                    i++;
                    if (depth == 0) return;
                    continue;
                }
                i++;
            }
            return;
        }

        // 数字 / true / false / null：吃到分隔符
        while (i < s.Length && s[i] != ',' && s[i] != '}' && s[i] != ']') i++;
    }

    private static string ReadString(string s, ref int i)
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
                    '"' => '"', '\\' => '\\', '/' => '/',
                    _ => e
                });
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static List<float> ReadNumberArray(string s, ref int i)
    {
        var list = new List<float>();
        SkipWs(s, ref i);
        if (i >= s.Length || s[i] != '[') return list;
        i++;
        while (i < s.Length)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) break;
            if (s[i] == ']') { i++; break; }
            if (s[i] == ',') { i++; continue; }

            var start = i;
            while (i < s.Length && s[i] != ',' && s[i] != ']') i++;
            var raw = s.Substring(start, i - start).Trim();
            if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var f))
                list.Add(f);
        }
        return list;
    }

    /// <summary>读一个「值都是数组或标量」的扁平对象（房间那一层）。</summary>
    private static Dictionary<string, List<float>> ReadFlatObject(string s, ref int i)
    {
        var d = new Dictionary<string, List<float>>();
        i++; // 跳过 {
        while (i < s.Length)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) break;
            if (s[i] == '}') { i++; break; }
            if (s[i] == ',') { i++; continue; }
            if (s[i] != '"') { i++; continue; }

            var k = ReadString(s, ref i);
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ':') i++;
            SkipWs(s, ref i);

            if (i < s.Length && s[i] == '[')
                d[k] = ReadNumberArray(s, ref i);
            else
                SkipValue(s, ref i);
        }
        return d;
    }
}
