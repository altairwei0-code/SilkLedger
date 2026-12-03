using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;

namespace SilkLedger;

/// <summary>
/// 场景连接图，用来算「从当前场景去目标场景，下一跳是哪个房间」。
///
/// 数据来自 data/scene_graph.json（tools/build_scene_graph.py 生成）。
/// 图是无向的：能走过去就能走回来。
///
/// 为什么需要它：追踪时人跟物品常常在同一个区域的不同房间
/// （比如人在 Dock_01、燧石板在 Dock_02b，都是深坞）。
/// 这时候直线距离没意义，但可以告诉玩家「先去 Dock_08」这种具体一步。
/// </summary>
public sealed class SceneGraph
{
    private readonly Dictionary<string, List<string>> _adj =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _canonical =
        new(StringComparer.OrdinalIgnoreCase);

    public int NodeCount => _adj.Count;

    public static SceneGraph? Load(string path, ManualLogSource log)
    {
        if (!File.Exists(path))
        {
            log.LogWarning($"[graph] 找不到 {path}");
            return null;
        }

        try
        {
            var g = new SceneGraph();
            var text = File.ReadAllText(path);

            // 极简解析：{"A":["B","C"],...}
            // 复用 MiniJson 的对象数组解析不合适（这是对象不是数组），
            // 这里手写一遍，格式固定、够用。
            int i = 0;
            SkipWs(text, ref i);
            if (i >= text.Length || text[i] != '{') return null;
            i++;

            while (i < text.Length)
            {
                SkipWs(text, ref i);
                if (i >= text.Length) break;
                if (text[i] == '}') break;
                if (text[i] == ',') { i++; continue; }
                if (text[i] != '"') { i++; continue; }

                var key = ReadString(text, ref i);
                SkipWs(text, ref i);
                if (i < text.Length && text[i] == ':') i++;
                SkipWs(text, ref i);

                var list = new List<string>();
                if (i < text.Length && text[i] == '[')
                {
                    i++;
                    while (i < text.Length)
                    {
                        SkipWs(text, ref i);
                        if (i >= text.Length) break;
                        if (text[i] == ']') { i++; break; }
                        if (text[i] == ',') { i++; continue; }
                        if (text[i] == '"') list.Add(ReadString(text, ref i));
                        else i++;
                    }
                }

                if (!string.IsNullOrWhiteSpace(key))
                {
                    g._adj[key] = list;
                    g._canonical[key] = key;
                }
            }

            log.LogInfo($"[graph] 载入 {g._adj.Count} 个场景的连接关系");
            return g;
        }
        catch (Exception e)
        {
            log.LogError($"[graph] 解析失败: {e.Message}");
            return null;
        }
    }

    /// <summary>把大小写不统一的场景名归一到图里的写法。</summary>
    private string Canon(string scene) =>
        _canonical.TryGetValue(scene, out var c) ? c : scene;

    /// <summary>
    /// BFS 找最短路径，返回路径上的第二个节点（下一跳）。
    /// 已经同场景、或不可达，返回 null。
    /// </summary>
    public string? NextStep(string from, string to)
    {
        try
        {
            var a = Canon(from);
            var b = Canon(to);
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return null;
            if (!_adj.ContainsKey(a) || !_adj.ContainsKey(b)) return null;

            var prev = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                [a] = null
            };
            var queue = new Queue<string>();
            queue.Enqueue(a);

            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                if (!_adj.TryGetValue(cur, out var neighbors)) continue;

                foreach (var n in neighbors)
                {
                    if (prev.ContainsKey(n)) continue;
                    prev[n] = cur;

                    if (string.Equals(n, b, StringComparison.OrdinalIgnoreCase))
                        return ReconstructNext(prev, b);

                    queue.Enqueue(n);
                }
            }
            return null;
        }
        catch { return null; }
    }

    /// <summary>从 prev 链回溯到起点，取路径上的第二个节点。</summary>
    private static string? ReconstructNext(Dictionary<string, string?> prev, string end)
    {
        var path = new List<string>();
        string? cur = end;
        while (cur != null)
        {
            path.Add(cur);
            cur = prev.TryGetValue(cur, out var p) ? p : null;
        }
        path.Reverse();
        return path.Count >= 2 ? path[1] : null;
    }

    // ---------- 极简 JSON 辅助 ----------

    private static void SkipWs(string s, ref int i)
    {
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
    }

    private static string ReadString(string s, ref int i)
    {
        var sb = new System.Text.StringBuilder();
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
}
