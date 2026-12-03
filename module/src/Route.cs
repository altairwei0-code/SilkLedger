using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;

namespace SilkLedger;

/// <summary>
/// 主线能力流程表。回答"我现在该去哪拿什么"。
///
/// 这是一份纯数据（data/route.json），因为"先拿钩爪还是先拿斗篷"
/// 属于攻略知识，游戏数据里没有。逻辑只做一件事：
/// 按 step 顺序找第一个 owned=false 的条目，那就是"下一步"。
/// </summary>
public sealed class Route
{
    public sealed class Step
    {
        public int Index;
        public string Field = "";
        public string Name = "";
        public string Zone = "";
        /// <summary>该能力的具体场景。空表示只知道区域，不知道房间。</summary>
        public string Scene = "";
        public string Hint = "";
        public bool Owned;
    }

    private readonly List<Step> _steps = new();
    public IReadOnlyList<Step> Steps => _steps;
    public int Count => _steps.Count;

    public static Route? Load(string path, ManualLogSource log)
    {
        if (!File.Exists(path))
        {
            log.LogWarning($"[route] 找不到 {path}");
            return null;
        }

        try
        {
            var text = File.ReadAllText(path);
            var route = new Route();

            foreach (var obj in MiniJson.ParseArrayOfObjects(text))
            {
                var s = new Step
                {
                    Index = (int)MiniJson.Num(obj, "step"),
                    Field = MiniJson.Str(obj, "field"),
                    Name = MiniJson.Str(obj, "name"),
                    Zone = MiniJson.Str(obj, "zone"),
                    Scene = MiniJson.Str(obj, "scene"),
                    Hint = MiniJson.Str(obj, "hint"),
                };
                if (string.IsNullOrWhiteSpace(s.Field)) continue;
                route._steps.Add(s);
            }

            route._steps.Sort((a, b) => a.Index.CompareTo(b.Index));
            log.LogInfo($"[route] 载入 {route._steps.Count} 步主线流程");
            return route;
        }
        catch (Exception e)
        {
            log.LogError($"[route] 解析失败: {e.Message}");
            return null;
        }
    }

    /// <summary>把当前能力状态写回步骤，然后返回"下一步"。全部拿到则返回 null。</summary>
    public Step? Evaluate(IEnumerable<GameSnapshot.AbilityState> abilities)
    {
        var owned = abilities
            .Where(a => a.Owned)
            .Select(a => a.Field)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var s in _steps)
            s.Owned = owned.Contains(s.Field);

        return _steps.FirstOrDefault(s => !s.Owned);
    }

    /// <summary>已经走过的步数。</summary>
    public int CompletedCount => _steps.Count(s => s.Owned);

    /// <summary>给面板用的简短流程文本。ascii=true 时用英文避免字体问题。</summary>
    public string Render(int maxRows = 8, bool ascii = false)
    {
        if (_steps.Count == 0) return "";

        var sb = new System.Text.StringBuilder();
        var nextFound = false;

        foreach (var s in _steps.Take(maxRows))
        {
            var label = ascii ? s.Field : s.Name;
            var zone = ascii ? s.Zone : ZoneNames.Of(s.Zone);

            if (s.Owned)
            {
                sb.AppendLine(ascii ? $"  [x] {label}" : $"　<color=#6fae6f>✓</color> {label}");
                continue;
            }

            if (!nextFound)
            {
                nextFound = true;
                sb.AppendLine(ascii
                    ? $"  >> {label}  ({zone})"
                    : $"　<color=#c9a227>▶</color> <color=#e8d48a>{label}</color>　<color=#8c8a84>{zone}</color>");

                if (!string.IsNullOrEmpty(s.Hint))
                    sb.AppendLine(ascii
                        ? $"     {s.Hint}"
                        : $"　　<color=#8c8a84>{s.Hint}</color>");
            }
            else
            {
                sb.AppendLine(ascii ? $"  [ ] {label}" : $"　<color=#5a5852>○</color> {label}");
            }
        }

        if (_steps.Count > maxRows)
            sb.AppendLine(ascii ? $"  ... {_steps.Count} steps total"
                                : $"　<color=#8c8a84>…共 {_steps.Count} 步</color>");

        return sb.ToString();
    }
}
