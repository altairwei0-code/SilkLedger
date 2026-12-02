using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx.Logging;

namespace SilkLedger;

/// <summary>
/// 深度结构探查：搞清楚 PlayerData.Tools / Relics / Collectables 这几个容器的真实形状。
/// 只在按 F10 时跑。
/// </summary>
public sealed class Diagnostics
{
    private readonly ManualLogSource _log;
    public Diagnostics(ManualLogSource log) => _log = log;

    private static Assembly? GameAsm =>
        AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");

    public string Run()
    {
        var sb = new StringBuilder();
        void W(string s) { sb.AppendLine(s); _log.LogInfo("[diag] " + s); }

        var asm = GameAsm;
        if (asm == null) { W("!! 找不到程序集"); return sb.ToString(); }

        var tGM = asm.GetType("GameManager", false);
        var tPD = asm.GetType("PlayerData", false);
        var gm = tGM == null ? null : GetStatic(tGM, "instance");
        if (gm == null) { W("!! GameManager 未就绪"); return sb.ToString(); }

        var fPD = tGM!.GetField("playerData",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        var pd = fPD?.GetValue(fPD.IsStatic ? null : gm);
        if (pd == null) { W("!! playerData 为空"); return sb.ToString(); }

        W($"=== 基础校验 ===");
        W($"playTime={ReadLong(pd, "playTime")}  completion={ReadInt(pd, "completionPercentage")}  geo={ReadInt(pd, "geo")}");

        // 逐个容器深度展开
        foreach (var name in new[] { "Tools", "Relics", "Collectables", "MementosDeposited", "MateriumCollected" })
        {
            W("");
            W($"=== PlayerData.{name} ===");
            var v = Member(pd, name);
            if (v == null) { W("  null"); continue; }
            Describe(v, "  ", W, depth: 0);
        }

        // 交叉验证：拿一个已知工具去查
        W("");
        W($"=== 交叉验证：工具是否已拥有 ===");
        var tTool = asm.GetType("ToolItemManager", false);
        var mi = tTool?.GetMethod("GetAllTools", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (mi != null)
        {
            try
            {
                var list = mi.Invoke(null, null) as IEnumerable;
                if (list != null)
                {
                    var shown = 0;
                    foreach (var item in list)
                    {
                        if (item == null || shown++ >= 5) continue;
                        W($"  工具 {Member(item, "displayName") ?? "?"}:");
                        W($"    类型={item.GetType().Name}");
                        foreach (var f in item.GetType().GetFields(
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                        {
                            if (f.Name is "displayName" or "name" or "nameCache" or "cachedName")
                                W($"      {f.Name} = {Safe(f.GetValue(item))}");
                        }
                        // 试调用 CollectedAmount
                        var ca = item.GetType().GetProperty("CollectedAmount",
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        W($"    CollectedAmount 属性存在={ca != null}");
                        if (ca != null)
                        {
                            try { W($"      = {ca.GetValue(item)}"); } catch (Exception e) { W($"      异常 {e.InnerException?.Message}"); }
                        }
                    }
                }
            }
            catch (Exception e) { W($"  GetAllTools 异常: {e.InnerException?.Message ?? e.Message}"); }
        }

        return sb.ToString();
    }

    /// <summary>递归描述一个对象：类型、字段、集合内容。</summary>
    private static void Describe(object obj, string indent, Action<string> W, int depth)
    {
        if (depth > 2) { W($"{indent}(深度截断)"); return; }
        var t = obj.GetType();
        W($"{indent}类型: {t.FullName}");
        W($"{indent}基类: {t.BaseType?.FullName ?? "无"}");

        if (obj is IEnumerable en && obj is not string)
        {
            var n = 0;
            var previews = new List<string>();
            foreach (var e in en)
            {
                if (n++ < 5) previews.Add(Safe(e));
            }
            W($"{indent}元素数(枚举前{Math.Min(n, 5)}个): {string.Join(" | ", previews)}");
            W($"{indent}可枚举总数: {n}");
            return;
        }

        var fields = new List<FieldInfo>();
        for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            fields.AddRange(c.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                        BindingFlags.Instance | BindingFlags.DeclaredOnly));

        foreach (var f in fields)
        {
            object? v;
            try { v = f.GetValue(obj); } catch { v = "<读取失败>"; }
            var shape = v is IEnumerable && v is not string
                ? $"集合({(v is ICollection cc ? cc.Count.ToString() : "?")})"
                : Safe(v);
            W($"{indent}  .{f.Name} ({Short(f.FieldType)}) = {shape}");
        }

        // 公开方法里带 Get/Has/Contains 的
        var methods = t.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name.StartsWith("Get") || m.Name.StartsWith("Has") || m.Name.Contains("Contains"))
            .Select(m => m.Name).Distinct().Take(12).ToList();
        if (methods.Count > 0)
            W($"{indent}  相关方法: {string.Join(", ", methods)}");
    }

    private static string Short(Type t) =>
        t.IsGenericType
            ? $"{t.Name.Split('`')[0]}<{string.Join(",", t.GetGenericArguments().Select(Short))}>"
            : t.Name;

    private static string Safe(object? v)
    {
        if (v == null) return "null";
        if (v is string s) return s.Length > 40 ? s[..40] + "…" : s;
        if (v.GetType().IsPrimitive) return v.ToString() ?? "";
        return v.GetType().Name;
    }

    private static object? GetStatic(Type t, string name)
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var pi = t.GetProperty(name, F);
        if (pi != null) { try { return pi.GetValue(null); } catch { } }
        var fi = t.GetField(name, F);
        if (fi != null) { try { return fi.GetValue(null); } catch { } }
        return null;
    }

    private static object? Member(object? o, string name)
    {
        if (o == null) return null;
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        for (var c = o.GetType(); c != null; c = c.BaseType)
        {
            var pi = c.GetProperty(name, F | BindingFlags.DeclaredOnly);
            if (pi != null) { try { return pi.GetValue(o); } catch { } }
            var fi = c.GetField(name, F | BindingFlags.DeclaredOnly);
            if (fi != null) { try { return fi.GetValue(o); } catch { } }
        }
        return null;
    }

    private static int ReadInt(object o, string n) => Member(o, n) switch
    {
        int i => i, byte b => b, short s => s, float f => (int)f, _ => -1
    };

    private static long ReadLong(object o, string n) => Member(o, n) switch
    {
        long l => l, int i => i, _ => -1
    };
}
