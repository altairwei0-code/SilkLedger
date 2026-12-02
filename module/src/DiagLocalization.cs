using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;

namespace SilkLedger;

/// <summary>
/// 一次性诊断：搞清楚游戏的本地化表里有什么。
/// 按 F10 触发，输出到日志。
/// </summary>
public sealed class DiagLocalization
{
    private readonly ManualLogSource _log;
    public DiagLocalization(ManualLogSource log) => _log = log;

    public void Run()
    {
        void W(string s) => _log.LogInfo("[l10n] " + s);

        var asm = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "TeamCherry.Localization");
        if (asm == null) { W("找不到 TeamCherry.Localization 程序集"); return; }

        var tLang = asm.GetType("TeamCherry.Localization.Language", false)
                    ?? asm.GetType("Language", false);
        if (tLang == null) { W("找不到 Language 类型"); return; }

        W($"Language 类型: {tLang.FullName}");

        // 1. 当前语言
        try
        {
            var cur = tLang.GetMethod("CurrentLanguage",
                BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
            W($"当前语言: {cur}");
        }
        catch (Exception e) { W($"读语言失败: {e.Message}"); }

        // 2. 所有 sheet
        try
        {
            var mi = tLang.GetMethod("GetSheets", BindingFlags.Public | BindingFlags.Static);
            var sheets = mi?.Invoke(null, null) as IEnumerable;
            if (sheets != null)
            {
                var list = sheets.Cast<object>().Select(o => o?.ToString()).ToList();
                W($"sheet 共 {list.Count} 个: {string.Join(", ", list)}");

                // 每个 sheet 里取前几个 key
                var tKeys = tLang.GetMethod("GetKeys",
                    BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(string) }, null);
                foreach (var sh in list.Take(20))
                {
                    if (sh == null) continue;
                    try
                    {
                        var keys = tKeys?.Invoke(null, new object[] { sh }) as IEnumerable;
                        if (keys == null) continue;
                        var kl = keys.Cast<object>().Select(o => o?.ToString()).ToList();
                        W($"  [{sh}] {kl.Count} keys, 前 8: {string.Join(", ", kl.Take(8))}");
                    }
                    catch (Exception e) { W($"  [{sh}] 取 key 失败: {e.Message}"); }
                }
            }
            else W("GetSheets 返回 null");
        }
        catch (Exception e) { W($"GetSheets 失败: {e.Message}"); }

        // 3. 试查几个可能的地图区域 key
        W("--- 试查区域名 key ---");
        var candidates = new[]
        {
            "DOCKS", "MAP_DOCKS", "ZONE_DOCKS", "AREA_DOCKS",
            "DEEP_DOCKS", "Dock_01",
            "PATH_OF_BONE", "GREYMOOR", "CITY_OF_SONG",
        };
        foreach (var k in candidates)
        {
            var v = Get(tLang, k, null);
            W($"  '{k}' → {(v == null ? "(无)" : $"\"{v}\"")}");
        }

        // 4. 试查工具名 key
        W("--- 试查工具名 key ---");
        foreach (var k in new[] { "SILKSHOT_NAME", "WHITE_RING_NAME", "SNARE_NAME", "COMPASS_NAME" })
        {
            var v = Get(tLang, k, "Tools");
            W($"  Tools/'{k}' → {(v == null ? "(无)" : $"\"{v}\"")}");
        }
    }

    private static string? Get(Type tLang, string key, string? sheet)
    {
        try
        {
            if (!string.IsNullOrEmpty(sheet))
            {
                var m2 = tLang.GetMethod("Get",
                    BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(string), typeof(string) }, null);
                if (m2 != null) return m2.Invoke(null, new object[] { key, sheet }) as string;
            }
            var m1 = tLang.GetMethod("Get",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(string) }, null);
            return m1?.Invoke(null, new object[] { key }) as string;
        }
        catch { return null; }
    }
}
