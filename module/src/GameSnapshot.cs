using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;

namespace SilkLedger;

/// <summary>
/// 运行时快照。一次导出拿到全部信息：
///   - 能力开关（PlayerData.hasXxx）
///   - 全集目录（ToolItemManager.GetAllTools 等，含内部 ID + 中文名）
///   - 已拥有集合（PlayerData.Tools/Collectables/Relics 的 RuntimeData keys）
///   - 场景 → 区域映射（GameMap.GetMapZoneFromSceneName）
///
/// 全部防御式：字段缺失就跳过并记日志，绝不把异常抛进游戏。
/// </summary>
public sealed class GameSnapshot
{
    private readonly ManualLogSource _log;
    private readonly PinIndex? _pins;
    private readonly Route? _route;

    public GameSnapshot(ManualLogSource log, PinIndex? pins = null, Route? route = null)
    {
        _log = log;
        _pins = pins;
        _route = route;
    }

    // 主线能力，顺序即大致推进顺序
    public static readonly (string Field, string Label)[] Abilities =
    {
        ("hasNeedleThrow",  "丝线投掷"),
        ("hasQuill",        "羽笔"),
        ("hasDash",         "疾冲"),
        ("hasWalljump",     "攀墙跃"),
        ("hasDoubleJump",   "二段跃"),
        ("hasBrolly",       "飘浮斗篷"),
        ("hasSuperJump",    "超级跳"),
        ("hasHarpoonDash",  "钩索冲刺"),
        ("hasChargeSlash",  "蓄力斩"),
        ("hasSilkBossNeedle", "苍白之爪"),
        ("hasNeedolin",     "丝弦琴"),
        ("hasSilkSpecial",  "丝之技艺"),
        ("hasParry",        "格挡"),
        ("hasSilkBomb",     "丝爆弹"),
        ("hasSilkCharge",   "丝充能"),
        ("hasThreadSphere", "丝球"),
    };

    public sealed class AbilityState
    {
        public string Field = "";
        public string Label = "";
        public bool Owned;
    }

    public sealed class ItemState
    {
        public string Id = "";
        public string Display = "";
        public string Kind = "";
        public bool Owned;
        /// <summary>所在场景。遗物同名（4 个「骨卷轴」）时用来区分是哪一个。</summary>
        public string Scene = "";
        /// <summary>游戏内的图标精灵，渲染时用</summary>
        public UnityEngine.Sprite? Icon;
    }

    public sealed class ZoneSummary
    {
        public string Zone = "";
        public string Name = "";
        public int Total;
        public int Owned;
        public readonly List<ItemState> Missing = new();
        public bool IsCurrent;
    }

    public sealed class Report
    {
        public int Health, MaxHealth, Silk, SilkMax, Geo;
        public int NailLevel, HeartPieces, CompletionPercent;
        public long PlayTime;
        public string Scene = "";
        public string Zone = "";        // 枚举值，如 DOCKS
        public string ZoneName = "";    // 中文名，如 深坞
        public readonly List<AbilityState> Abilities = new();
        public readonly List<ItemState> Items = new();
        public readonly List<ZoneSummary> Zones = new();
        public string? NextAbility;
        public Route.Step? NextStep;
        public int CatalogFailures;
        /// <summary>有多少物品因为缺位置数据而没计入区域统计</summary>
        public int UnmappedItems;

        public int Owned(string k) => Items.Count(i => i.Kind == k && i.Owned);
        public int Total(string k) => Items.Count(i => i.Kind == k);
    }

    private Type? _tPD, _tGM;
    private object? _pd, _gm;

    private static Assembly? GameAsm =>
        AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");

    private Type? T(string n) => GameAsm?.GetType(n, false);

    private bool EnsureReady()
    {
        _tPD ??= T("PlayerData");
        _tGM ??= T("GameManager");
        if (_tPD == null || _tGM == null) return false;

        _gm ??= StaticMember(_tGM, "instance");
        if (_gm == null) return false;

        _pd ??= Member(_gm, "playerData") ?? StaticMember(_tPD, "instance");
        return _pd != null;
    }

    /// <summary>
    /// 当前场景名。GameManager.sceneName 是字段，缓存 FieldInfo 避免每帧
    /// 遍历父类链做反射查找（那是明显的性能开销）。
    /// </summary>
    private string SceneName
    {
        get
        {
            if (_gm == null) return "";
            try
            {
                _sceneField ??= FindInstanceField(_gm.GetType(), "sceneName");
                return _sceneField?.GetValue(_gm) as string ?? "";
            }
            catch { return ""; }
        }
    }

    private System.Reflection.FieldInfo? _sceneField;

    /// <summary>沿继承链找实例字段并缓存。</summary>
    private static System.Reflection.FieldInfo? FindInstanceField(Type t, string name)
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic |
                               BindingFlags.Instance | BindingFlags.DeclaredOnly;
        for (var c = t; c != null && c != typeof(object); c = c.BaseType)
        {
            var f = c.GetField(name, F);
            if (f != null) return f;
        }
        return null;
    }

    /// <summary>
    /// 存档是否已真正加载完。开场序列 / 主菜单里的 PlayerData 是空模版，
    /// 那时读出来全是 0，会误导人。
    /// 整个判断包 try/catch：它被 Update 每帧调用，不能抛。
    /// </summary>
    public bool IsSaveLoaded
    {
        get
        {
            try
            {
                if (!EnsureReady()) return false;
                var s = SceneName;
                return !string.IsNullOrEmpty(s)
                       && s != "Opening_Sequence"
                       && s != "Menu_Title"
                       && s != "Menu_End";
            }
            catch { return false; }
        }
    }

    // ---------- 反射 ----------

    private static object? StaticMember(Type t, string name)
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var pi = t.GetProperty(name, F);
        if (pi != null) { try { return pi.GetValue(null); } catch { } }
        var fi = t.GetField(name, F);
        if (fi != null) { try { return fi.GetValue(null); } catch { } }
        return null;
    }

    /// <summary>
    /// 沿继承链读实例成员。查找结果按 (类型, 名字) 缓存 —— 每次 GetField 都要
    /// 现场走一遍父类链，在每帧路径上累积起来很可观。
    /// </summary>
    private static object? Member(object? o, string name)
    {
        if (o == null) return null;
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        var key = (o.GetType(), name);
        if (!MemberCache.TryGetValue(key, out var acc))
        {
            acc = null;
            for (var c = o.GetType(); c != null; c = c.BaseType)
            {
                var pi = c.GetProperty(name, F | BindingFlags.DeclaredOnly);
                if (pi != null) { acc = pi; break; }
                var fi = c.GetField(name, F | BindingFlags.DeclaredOnly);
                if (fi != null) { acc = fi; break; }
            }
            MemberCache[key] = acc;
        }

        try
        {
            return acc switch
            {
                System.Reflection.PropertyInfo p => p.GetValue(o),
                System.Reflection.FieldInfo f => f.GetValue(o),
                _ => null,
            };
        }
        catch { return null; }
    }

    private static readonly Dictionary<(Type, string), object?> MemberCache = new();

    private bool PBool(string f) => Member(_pd, f) is bool b && b;

    /// <summary>
    /// 只读能力开关，不建目录、不取图标、不查本地化。
    /// 每帧调用的路径必须用这个——完整 Build() 要把 65 工具 + 87 收藏 + 21 遗物
    /// 全部反射 + 取 Sprite + 查 Language，一次上百毫秒，会看出明显卡顿。
    /// 返回 null 表示存档还没准备好。
    /// </summary>
    public List<(string Field, string Label, bool Owned)>? ReadAbilityFlags()
    {
        try
        {
            if (!EnsureReady()) return null;
            var list = new List<(string, string, bool)>(Abilities.Length);
            foreach (var (f, l) in Abilities)
                list.Add((f, l, PBool(f)));
            return list;
        }
        catch { return null; }
    }

    /// <summary>当前场景名，供轻量调用方用。避免每次都反射扫 AppDomain。</summary>
    public string CurrentScene
    {
        get
        {
            try { return EnsureReady() ? SceneName : ""; }
            catch { return ""; }
        }
    }

    /// <summary>场景名 → 区域枚举名（DOCKS / GREYMOOR...）。只查枚举，不查本地化。</summary>
    public string ZoneOfScene(string scene)
    {
        try { return ResolveZoneEnum(scene); }
        catch { return ""; }
    }

    // ---------- 玩家位置 ----------

    private object? _hero;
    private System.Reflection.PropertyInfo? _heroTransformProp;
    private bool _heroLookupFailed;

    /// <summary>
    /// 玩家在当前场景的局部坐标。读不到就返回 null（主菜单、过场、未进存档）。
    /// 只在需要时调用，别放进每帧路径。
    /// </summary>
    public Vector2? PlayerPosition()
    {
        try
        {
            if (_heroLookupFailed) return null;
            if (!EnsureReady()) return null;

            // GameManager.&lt;hero_ctrl&gt;k__BackingField 是 private 字段，
            // Member() 已经按名字缓存了 FieldInfo，这里直接读。
            _hero ??= Member(_gm, "<hero_ctrl>k__BackingField")
                      ?? StaticMember(T("HeroController"), "instance");
            if (_hero == null) return null;

            // HeroController 继承 MonoBehaviour，transform 在 MonoBehaviour 上
            _heroTransformProp ??= typeof(Component).GetProperty("transform");
            if (_heroTransformProp?.GetValue(_hero) is not Transform tr || tr == null)
                return null;

            var p = tr.position;
            return new Vector2(p.x, p.y);
        }
        catch
        {
            _heroLookupFailed = true;
            return null;
        }
    }

    private int PInt(string f, int fb = 0) => Member(_pd, f) switch
    {
        int i => i, byte b => b, short s => s, float x => (int)x, _ => fb
    };

    private long PLong(string f) => Member(_pd, f) switch
    {
        long l => l, int i => i, _ => 0L
    };

    /// <summary>
    /// 取目录列表。支持静态方法和实例方法。
    /// CollectableItemManager.GetAllCollectables 就是实例方法。
    /// </summary>
    private IEnumerable? StaticList(string typeName, string method)
    {
        var t = T(typeName);
        if (t == null) { _log.LogWarning($"[snap] 类型缺失 {typeName}"); return null; }

        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic |
                               BindingFlags.Static | BindingFlags.Instance;
        var mi = t.GetMethod(method, F);
        if (mi == null) { _log.LogWarning($"[snap] 方法缺失 {typeName}.{method}"); return null; }

        object? target = null;
        if (!mi.IsStatic)
        {
            // 实例方法：从场景里找该组件
            target = UnityEngine.Object.FindObjectOfType(t, true);
            if (target == null)
            {
                _log.LogWarning($"[snap] {typeName}.{method} 是实例方法但找不到实例");
                return null;
            }
        }

        try { return mi.Invoke(target, null) as IEnumerable; }
        catch (Exception e)
        {
            _log.LogWarning($"[snap] {typeName}.{method} 异常: {e.InnerException?.Message ?? e.Message}");
            return null;
        }
    }

    // ---------- 主流程 ----------

    public Report? Build()
    {
        try
        {
            return BuildInternal();
        }
        catch (Exception e)
        {
            _log.LogError($"[snap] Build 失败: {e}");
            return null;
        }
    }

    private Report? BuildInternal()
    {
        if (!EnsureReady()) return null;

        var zoneEnum = ResolveZoneEnum(SceneName);
        var r = new Report
        {
            Health = PInt("health"),
            MaxHealth = PInt("maxHealth"),
            Silk = PInt("silk"),
            SilkMax = PInt("silkMax"),
            Geo = PInt("geo"),
            NailLevel = PInt("nailUpgrades"),
            HeartPieces = PInt("heartPieces"),
            CompletionPercent = PInt("completionPercentage"),
            PlayTime = PLong("playTime"),
            Scene = SceneName,
            Zone = zoneEnum,
            ZoneName = ZoneDisplayName(zoneEnum),
        };

        foreach (var (f, l) in Abilities)
            r.Abilities.Add(new AbilityState { Field = f, Label = l, Owned = PBool(f) });

        // 用流程表算出"下一步"，比简单取第一个 false 更准（顺序是攻略知识）
        if (_route != null)
        {
            r.NextStep = _route.Evaluate(r.Abilities);
            r.NextAbility = r.NextStep?.Name;
        }
        else
        {
            r.NextAbility = r.Abilities.FirstOrDefault(a => !a.Owned)?.Label;
        }

        // 先取已拥有集合，再和全集比对
        var ownedTools = OwnedIds("Tools");
        var ownedCollect = OwnedIds("Collectables");
        var ownedRelics = OwnedIds("Relics");

        _log.LogInfo($"[snap] 已拥有: 工具 {ownedTools.Count} 收藏 {ownedCollect.Count} 遗物 {ownedRelics.Count}");

        BuildCatalog(r, "ToolItemManager", "GetAllTools", "Tool", ownedTools);
        BuildCatalog(r, "CollectableItemManager", "GetAllCollectables", "Collectable", ownedCollect);
        BuildCatalog(r, "CollectableRelicManager", "GetAllRelics", "Relic", ownedRelics);

        // 全集里没列出来、但玩家确实拥有的（保险起见补进去）
        AddOrphans(r.Items, "Tool", ownedTools);
        AddOrphans(r.Items, "Collectable", ownedCollect);
        AddOrphans(r.Items, "Relic", ownedRelics);

        BuildZoneView(r);
        return r;
    }

    /// <summary>按区域聚合：每区共几个、已拥有几个、缺哪些。</summary>
    /// <summary>
    /// 按区域聚合。
    ///
    /// 方向很重要：从位置数据反查物品，而不是拿物品去查位置。
    /// pins.json 里的 ID 是提取时的字符串，和运行时对象名不一定对得上；
    /// 反过来查会在名字对不上时丢掉整条记录，结果区域列表直接变空——实测踩过。
    /// </summary>
    private void BuildZoneView(Report r)
    {
        // 先算出「哪些物品没有位置数据」。这一步和位置表无关，位置表为空也要算，
        // 否则缺数据的提示永远不会出现（之前 UnmappedItems 一直是 0）。
        var mapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_pins != null)
        {
            foreach (var pin in _pins.All)
            {
                var n = Norm(pin.Id);
                if (n.Length > 0) mapped.Add(n);
            }
        }
        r.UnmappedItems = r.Items.Count(i => Norm(i.Id).Length > 0 && !mapped.Contains(Norm(i.Id)));

        if (_pins == null) return;

        // 汇总所有已拥有的内部 ID，供位置表反向匹配
        var ownedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ownedNorm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in new[] { "Tools", "Collectables", "Relics" })
        {
            foreach (var id in OwnedIds(field))
            {
                ownedIds.Add(id);
                var n = Norm(id);
                if (n.Length > 0) ownedNorm.Add(n);
            }
        }

        var byZone = new Dictionary<string, ZoneSummary>(StringComparer.OrdinalIgnoreCase);
        var matched = 0;

        foreach (var pin in _pins.All)
        {
            var owned = ownedIds.Contains(pin.Id) || ownedNorm.Contains(Norm(pin.Id));
            if (owned) matched++;

            if (!byZone.TryGetValue(pin.Zone, out var zs))
            {
                zs = new ZoneSummary { Zone = pin.Zone, Name = ZoneDisplayName(pin.Zone) };
                byZone[pin.Zone] = zs;
            }

            zs.Total++;
            if (owned)
            {
                zs.Owned++;
            }
            else
            {
                // 显示名和图标都从运行时全集里找，找不到就退回内部 ID
                var match = r.Items.FirstOrDefault(i =>
                    string.Equals(i.Id, pin.Id, StringComparison.OrdinalIgnoreCase)
                    || Norm(i.Id) == Norm(pin.Id));

                zs.Missing.Add(new ItemState
                {
                    Id = pin.Id,
                    Display = string.IsNullOrWhiteSpace(match?.Display) ? pin.Id : match!.Display,
                    Kind = pin.Kind,
                    Scene = pin.Scene,
                    Owned = false,
                    Icon = match?.Icon,
                });
            }
        }

        _log.LogInfo($"[snap] 区域聚合: 位置表 {_pins.Count} 条，匹配已拥有 {matched}");

        foreach (var zs in byZone.Values)
        {
            zs.IsCurrent = string.Equals(zs.Zone, r.Zone, StringComparison.OrdinalIgnoreCase);
            zs.Missing.Sort((a, b) => string.Compare(a.Display, b.Display, StringComparison.Ordinal));
            r.Zones.Add(zs);
        }

        r.Zones.Sort((a, b) =>
        {
            if (a.IsCurrent != b.IsCurrent) return a.IsCurrent ? -1 : 1;
            return (a.Total - a.Owned).CompareTo(b.Total - b.Owned);
        });
    }

    /// <summary>读 PlayerData.Xxx 的拥有集合。
    /// 优先用容器自带的 Enumerate()（游戏自己维护的遍历），
    /// 失败再退回 RuntimeData / savedData 字段直读。</summary>
    private HashSet<string> OwnedIds(string pdataField)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var container = Member(_pd, pdataField);
        if (container == null)
        {
            _log.LogWarning($"[snap] PlayerData.{pdataField} 为 null");
            return set;
        }

        // 1) 容器自带的 Enumerate()
        try
        {
            var mi = container.GetType().GetMethod("Enumerate",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (mi != null && mi.Invoke(container, null) is IEnumerable seq)
            {
                foreach (var e in seq)
                {
                    var n = ExtractName(e);
                    if (!string.IsNullOrWhiteSpace(n)) set.Add(n!);
                }
                if (set.Count > 0)
                {
                    _log.LogInfo($"[snap] {pdataField}.Enumerate() → {set.Count} 项");
                    return set;
                }
                _log.LogInfo($"[snap] {pdataField}.Enumerate() 返回空");
            }
            else _log.LogInfo($"[snap] {pdataField} 没有 Enumerate()");
        }
        catch (Exception e) { _log.LogWarning($"[snap] {pdataField}.Enumerate 失败: {e.InnerException?.Message ?? e.Message}"); }

        // 2) 直读字段
        foreach (var fieldName in new[] { "RuntimeData", "savedData" })
        {
            var rt = Member(container, fieldName);
            if (rt == null) { _log.LogInfo($"[snap] {pdataField}.{fieldName} = null"); continue; }

            var before = set.Count;
            if (rt is IDictionary dict)
            {
                foreach (DictionaryEntry e in dict)
                {
                    var k = e.Key?.ToString();
                    if (!string.IsNullOrWhiteSpace(k)) set.Add(k);
                }
            }
            else if (rt is IEnumerable en)
            {
                foreach (var it in en)
                {
                    var n = ExtractName(it);
                    if (!string.IsNullOrWhiteSpace(n)) set.Add(n!);
                }
            }

            _log.LogInfo($"[snap] {pdataField}.{fieldName} ({rt.GetType().Name}) → +{set.Count - before} 项，累计 {set.Count}");
            if (set.Count > 0) break;
        }

        return set;
    }

    /// <summary>从一个条目里抽名字。字典项 / NamedData / 裸字符串都试一遍。</summary>
    private static string? ExtractName(object? item)
    {
        if (item == null) return null;
        if (item is string s) return s;
        return Member(item, "Name") as string
               ?? Member(item, "name") as string
               ?? Member(item, "Key") as string;
    }

    /// <summary>归一化：去空格/下划线/连字符并小写。两边都归一后再比才能容错。</summary>
    internal static string Norm(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>用 ScriptableObject 全集建立目录，并标记是否已拥有。</summary>
    /// <summary>
    /// 取物品的本地化显示名。
    /// displayName 是 TeamCherry.Localization.LocalisedString 值类型（含 Sheet + Key），
    /// 直接当 string 读永远是 null——这就是之前翻译出错的原因。
    /// 正确做法：读出 Sheet/Key，再走 Language.Get(key, sheet)。
    /// </summary>
    private string LocalisedName(object item, string fallback)
    {
        // 1. 游戏自带的 GetDisplayName —— 它内部会走本地化
        //    签名是 GetDisplayName(ReadSource) -> string，参数是枚举。
        //    以前传 false：值类型装不进去，异常被吞，等于一直没生效，
        //    所以 Dresses / Blue Goop Jar / Slab Key 这些才显示英文内部名。
        try
        {
            var mi = item.GetType().GetMethod("GetDisplayName",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (mi != null)
            {
                var ps = mi.GetParameters();
                var args = new object?[ps.Length];
                for (var i = 0; i < ps.Length; i++)
                    args[i] = DefaultOf(ps[i].ParameterType);
                var v = mi.Invoke(item, args);
                if (v is string s && !string.IsNullOrWhiteSpace(s)) return s;
            }
        }
        catch { }

        // 2. 遗物：名字在 RelicType.typeName 上（CollectableRelic 自己只有 description）
        try
        {
            var rt = Member(item, "RelicType") ?? Member(item, "relicType");
            if (rt != null)
            {
                var ls = Member(rt, "typeName");
                if (ls != null)
                {
                    var sheet = Member(ls, "Sheet") as string;
                    var key = Member(ls, "Key") as string;
                    var text = LanguageGet(key, sheet);
                    if (!string.IsNullOrWhiteSpace(text)) return text!;
                }
            }
        }
        catch { }

        // 3. LocalisedString.displayName 手动查表
        try
        {
            var ls = Member(item, "displayName");
            if (ls != null)
            {
                var sheet = Member(ls, "Sheet") as string;
                var key = Member(ls, "Key") as string;
                var text = LanguageGet(key, sheet);
                if (!string.IsNullOrWhiteSpace(text)) return text!;
            }
        }
        catch { }

        // 3. CollectableItemRelicType.typeName
        try
        {
            var ls = Member(item, "typeName");
            if (ls != null)
            {
                var sheet = Member(ls, "Sheet") as string;
                var key = Member(ls, "Key") as string;
                var text = LanguageGet(key, sheet);
                if (!string.IsNullOrWhiteSpace(text)) return text!;
            }
        }
        catch { }

        // 4. 收集品：顶层 displayName 是空的，名字在 states[].DisplayName 里
        //    （Quill / Growstone / Dresses / Slab Key 这些都是）
        try
        {
            if (Member(item, "states") is System.Collections.IEnumerable states)
            {
                foreach (var st in states)
                {
                    if (st == null) continue;
                    var ls = Member(st, "DisplayName");
                    if (ls == null) continue;
                    var sheet = Member(ls, "Sheet") as string;
                    var key = Member(ls, "Key") as string;
                    var text = LanguageGet(key, sheet);
                    if (!string.IsNullOrWhiteSpace(text)) return text!;
                }
            }
        }
        catch { }

        // 4. 最后一招：拿内部 ID 去几个常见 sheet 里按"名字形似"反查
        //    适合 Quill / Slab Key 这类没有 LocalisedString 字段的物品
        try
        {
            var guess = GuessKeyFromId(item, fallback);
            if (guess != null) return guess;
        }
        catch { }

        // 5. 游戏本身就没给本地化名的（displayName 是 null 而不是空串）：
        //    Lifeblood Syringe / Flea Brew。用坐标系里手工补的译名，
        //    免得面板上中英混排。
        var alias = ItemAliases.Of(fallback);
        if (alias != null) return alias;

        return fallback;
    }

    /// <summary>
    /// 用内部 ID 猜本地化 key。Quill → INV_NAME_QUILL 之类。
    /// 只在其它方式都失败时用。
    /// </summary>
    private string? GuessKeyFromId(object item, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;

        // 内部 ID → key 的常见变形
        var baseName = new string(id.Select(c =>
            char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_').ToArray())
            .Trim('_');

        // 去掉连续下划线
        while (baseName.Contains("__")) baseName = baseName.Replace("__", "_");

        foreach (var prefix in new[] { "INV_NAME_", "" })
        {
            var key = prefix + baseName;
            foreach (var sheet in new[] { "UI", "Tools", "Journal" })
            {
                var v = LanguageGet(key, sheet);
                if (!string.IsNullOrWhiteSpace(v) && !v.StartsWith("#!#")) return v;
            }
        }
        return null;
    }

    /// <summary>调游戏的 Language.Get(key, sheet)。</summary>
    private string? LanguageGet(string? key, string? sheet)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        try
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "TeamCherry.Localization");
            var t = asm?.GetType("TeamCherry.Localization.Language", false)
                    ?? asm?.GetType("Language", false);
            if (t == null) return null;

            // 优先带 sheet 的重载
            if (!string.IsNullOrWhiteSpace(sheet))
            {
                var m2 = t.GetMethod("Get",
                    BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(string), typeof(string) }, null);
                if (m2 != null)
                {
                    var v = m2.Invoke(null, new object[] { key, sheet }) as string;
                    if (IsLocalized(v)) return v;
                }
            }

            var m1 = t.GetMethod("Get",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(string) }, null);
            var r = m1?.Invoke(null, new object[] { key }) as string;
            return IsLocalized(r) ? r : null;
        }
        catch (Exception e)
        {
            if (!_langErrorLogged)
            {
                _langErrorLogged = true;
                _log.LogWarning($"[snap] Language.Get 失败: {e.InnerException?.Message ?? e.Message}");
            }
            return null;
        }
    }

    /// <summary>
    /// 判断 Language.Get 的返回值是不是真的本地化文本。
    /// 查不到 key 时游戏返回 "#!#KEY#!#" 这种哨兵串，只判 null/空会让它直接显示出来
    /// （面板上出现过 "#!#CORAL_CAVERNS#!#"）。
    /// </summary>
    private static bool IsLocalized(string? s) =>
        !string.IsNullOrWhiteSpace(s) && !s!.StartsWith("#!#", StringComparison.Ordinal);

    private bool _langErrorLogged;

    private void BuildCatalog(Report r, string typeName, string method, string kind, HashSet<string> owned)
    {
        var list = StaticList(typeName, method);
        if (list == null) { r.CatalogFailures++; return; }

        // 拥有集合也做一份归一化版，两边归一后才能匹配上
        var ownedNorm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in owned)
        {
            var n = Norm(o);
            if (n.Length > 0) ownedNorm.Add(n);
        }

        var n2 = 0;
        var typeLogged = false;
        foreach (var item in list)
        {
            if (item == null) continue;

            // 首次遇到时把对象的真实形状打出来，方便定位本地化字段
            if (!typeLogged)
            {
                typeLogged = true;
                var ty = item.GetType();
                var fields = new List<string>();
                for (var c = ty; c != null && c != typeof(object); c = c.BaseType)
                {
                    foreach (var f in c.GetFields(BindingFlags.Public | BindingFlags.NonPublic |
                                                   BindingFlags.Instance | BindingFlags.DeclaredOnly))
                        fields.Add($"{f.Name}:{f.FieldType.Name}");
                }
                _log.LogInfo($"[snap] {kind} 元素类型 {ty.Name} 字段: {string.Join(" ", fields.Take(24))}");
            }

            // 内部 ID：Unity 对象名优先，它是游戏真实标识（如 "Silk Snare"）
            var id = Member(item, "name") as string
                     ?? Member(item, "nameCache") as string;
            if (string.IsNullOrWhiteSpace(id)) id = LocalisedName(item, "");
            if (string.IsNullOrWhiteSpace(id)) continue;

            // 显示名：优先游戏本地化，退而用 ID
            var display = LocalisedName(item, id);

            // 已拥有判定：归一化后比对，避免 Silk Snare / SilkSnare 这类差异漏匹配
            var isOwned = owned.Contains(id) || owned.Contains(display)
                          || ownedNorm.Contains(Norm(id)) || ownedNorm.Contains(Norm(display));

            r.Items.Add(new ItemState
            {
                Id = id,
                Display = display,
                Kind = kind,
                Owned = isOwned,
                Icon = GrabIcon(item),
            });
            n2++;
        }

        var hit = r.Items.Count(i => i.Kind == kind && i.Owned);
        var withIcon = r.Items.Count(i => i.Kind == kind && i.Icon != null);
        _log.LogInfo($"[snap] {kind} 目录 {n2} 条，已拥有 {hit}，带图标 {withIcon}");

        // 没拿到图标的举例，方便判断是哪些字段失败
        if (withIcon < n2)
        {
            var noIcon = r.Items.Where(i => i.Kind == kind && i.Icon == null)
                                .Take(4).Select(i => i.Display);
            _log.LogInfo($"[snap] {kind} 无图标示例: {string.Join(", ", noIcon)}");
        }
    }

    /// <summary>
    /// 取物品图标。不同类字段名不同，按优先级试。
    /// 这些都是游戏内的 Sprite，无需外部图片资源。
    /// </summary>
    private static UnityEngine.Sprite? GrabIcon(object item)
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        // 1) 游戏自带的取图标方法
        //    签名用 dnfile 解过 Assembly-CSharp，确认如下：
        //      CollectableItem.GetCollectionIcon()       -> Sprite  无参
        //      CollectableItem.GetPopupIcon()            -> Sprite  无参
        //      CollectableItem.GetIcon(ReadSource)       -> Sprite  一个枚举
        //      ToolItem.GetInventorySprite(IconVariants) -> Sprite  一个枚举
        //    原来给单参方法传 false / null：枚举是值类型，装不进去就抛异常，
        //    被 catch 吞掉，等于这两条一直空转。要按参数类型造默认值。
        foreach (var method in new[] { "GetCollectionIcon", "GetPopupIcon", "GetIcon", "GetInventorySprite" })
        {
            try
            {
                var mi = item.GetType().GetMethod(method, F);
                if (mi == null) continue;
                var ps = mi.GetParameters();
                var args = new object?[ps.Length];
                for (var i = 0; i < ps.Length; i++)
                    args[i] = DefaultOf(ps[i].ParameterType);
                if (mi.Invoke(item, args) is UnityEngine.Sprite s && s != null) return s;
            }
            catch { }
        }

        // 2) 本对象上的字段
        var direct = PickSprite(item);
        if (direct != null) return direct;

        // 3) 遗物：图标在 RelicType 上（CollectableRelic 自己只有 description）
        foreach (var holder in new[] { "RelicType", "relicType", "type" })
        {
            try
            {
                var rt = Member(item, holder);
                if (rt == null) continue;

                var s2 = PickSprite(rt);
                if (s2 != null) return s2;

                var mi2 = rt.GetType().GetMethod("GetIcon", F);
                if (mi2 != null)
                {
                    var ps = mi2.GetParameters();
                    var args = new object?[ps.Length];
                    for (var i = 0; i < ps.Length; i++)
                        args[i] = DefaultOf(ps[i].ParameterType);
                    var v2 = mi2.Invoke(rt, args);
                    if (v2 is UnityEngine.Sprite s3 && s3 != null) return s3;
                }
            }
            catch { }
        }

        // 4) 收集品：图标在 states[].Icon 里（CollectableItemStates 顶层没有图标字段）。
        //    Dresses / Quill / Slab Key / Silk Grub 这类全靠这里，之前全丢。
        var fromStates = PickStateIcon(item);
        if (fromStates != null) return fromStates;

        return null;
    }

    /// <summary>
    /// 从 states[] / singleIcons[] 里挑一个图标。
    /// states 是多形态（Quill 有 7 种、Slab Key 有 7 种），优先挑 Test 为空的那个
    /// —— 那就是「默认形态」，不会因为玩家还没满足条件而显示错图。
    /// </summary>
    private static UnityEngine.Sprite? PickStateIcon(object item)
    {
        // 4a) states[]
        try
        {
            if (Member(item, "states") is System.Collections.IEnumerable states)
            {
                UnityEngine.Sprite? fallback = null;
                foreach (var st in states)
                {
                    if (st == null) continue;
                    var sp = Member(st, "Icon") as UnityEngine.Sprite;
                    if (sp == null) continue;
                    fallback ??= sp;
                    if (TestIsEmpty(Member(st, "Test"))) return sp;
                }
                if (fallback != null) return fallback;
            }
        }
        catch { }

        // 4b) singleIcons[]（Cog Heart Pieces 这种没有 states，只有一个图标池）
        try
        {
            if (Member(item, "singleIcons") is System.Collections.IEnumerable icons)
                foreach (var it in icons)
                    if (it is UnityEngine.Sprite sp && sp != null) return sp;
        }
        catch { }

        try
        {
            if (Member(item, "singleIcon") is UnityEngine.Sprite solo && solo != null) return solo;
        }
        catch { }

        return null;
    }

    /// <summary>PlayerDataTest 是不是「无条件」。TestGroups 为空或所有组都没有 Test 就算空。</summary>
    private static bool TestIsEmpty(object? test)
    {
        if (test == null) return true;
        try
        {
            if (Member(test, "TestGroups") is not System.Collections.IEnumerable groups) return true;
            foreach (var g in groups)
            {
                if (g == null) continue;
                if (Member(g, "Tests") is System.Collections.IEnumerable tests)
                    foreach (var _ in tests) return false;
            }
            return true;
        }
        catch { return true; }
    }

    /// <summary>
    /// 给反射参数造「该类型的默认值」。
    /// 枚举取 0 号（ReadSource / IconVariants 的 0 都是普通/默认档），
    /// 其它值类型用 Activator，引用类型给 null。
    /// </summary>
    private static object? DefaultOf(Type t)
    {
        try
        {
            if (!t.IsValueType) return null;
            if (t.IsEnum) return Enum.ToObject(t, 0);
            return Activator.CreateInstance(t);
        }
        catch { return null; }
    }

    private static UnityEngine.Sprite? PickSprite(object obj)
    {
        foreach (var name in new[]
                 {
                     "icon", "tinyIcon", "typeIcon",
                     "inventorySprite", "hudSprite",
                 })
        {
            try
            {
                var v = Member(obj, name);
                if (v is UnityEngine.Sprite sp && sp != null) return sp;
            }
            catch { }
        }
        return null;
    }

    private void AddOrphans(List<ItemState> items, string kind, HashSet<string> owned)
    {
        var known = new HashSet<string>(items.Where(i => i.Kind == kind)
            .SelectMany(i => new[] { i.Id, i.Display }), StringComparer.OrdinalIgnoreCase);
        foreach (var id in owned)
        {
            if (known.Contains(id)) continue;
            items.Add(new ItemState { Id = id, Display = id, Kind = kind, Owned = true });
        }
    }

    /// <summary>
    /// 场景名 → 区域中文名。
    /// 优先两步：GameMap.GetMapZoneFromSceneName 拿到枚举 → Language.Get(枚举名, "Map Zones")。
    /// 实测 Map Zones sheet 里 key 就是枚举原样（ABYSS / BONETOWN / CRADLE...）。
    /// </summary>
    private string ResolveZone(string scene)
    {
        var zoneEnum = ResolveZoneEnum(scene);
        if (string.IsNullOrEmpty(zoneEnum)) return scene;

        var localized = LanguageGet(zoneEnum, "Map Zones");
        return string.IsNullOrWhiteSpace(localized) ? zoneEnum : localized!;
    }

    /// <summary>枚举名 → 中文名。查不到才退回手工表。</summary>
    private string ZoneDisplayName(string zoneEnum)
    {
        var localized = LanguageGet(zoneEnum, "Map Zones");
        return string.IsNullOrWhiteSpace(localized) ? ZoneNames.Of(zoneEnum) : localized!;
    }

    /// <summary>只拿枚举名（DOCKS / GREYMOOR...），供本地化查表和 JSON 输出使用。</summary>
    private string ResolveZoneEnum(string scene)
    {
        if (string.IsNullOrEmpty(scene)) return "";

        var tMap = T("GameMap");
        try
        {
            var map = Member(_gm, "gameMap") ?? UnityEngine.Object.FindObjectOfType(tMap!);
            var mi = tMap?.GetMethod("GetMapZoneFromSceneName",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (mi != null && map != null)
            {
                var zone = mi.Invoke(map, new object[] { scene });
                if (zone != null)
                {
                    var s = zone.ToString();
                    if (!string.IsNullOrEmpty(s) && s != "NONE") return s;
                }
            }
        }
        catch (Exception e)
        {
            _log.LogWarning($"[snap] GetMapZoneFromSceneName 失败: {e.InnerException?.Message ?? e.Message}");
        }

        return ZoneNames.FromScene(scene);
    }

    // ---------- 输出 ----------

    public string ToJson(Report r)
    {
        var w = new JsonWriter();
        w.BeginObject();
        w.Prop("scene", r.Scene).Prop("zone", r.Zone).Prop("zoneName", r.ZoneName);
        w.Prop("health", r.Health).Prop("maxHealth", r.MaxHealth);
        w.Prop("silk", r.Silk).Prop("silkMax", r.SilkMax);
        w.Prop("geo", r.Geo).Prop("nailLevel", r.NailLevel);
        w.Prop("heartPieces", r.HeartPieces);
        w.Prop("completionPercent", r.CompletionPercent);
        w.Prop("playTimeSeconds", r.PlayTime);
        w.Prop("nextAbility", r.NextAbility);
        if (r.NextStep != null)
        {
            w.Key("nextStep").BeginObject();
            w.Prop("step", r.NextStep.Index).Prop("name", r.NextStep.Name)
             .Prop("zone", r.NextStep.Zone)
             .Prop("zoneName", ZoneDisplayName(r.NextStep.Zone))
             .Prop("hint", r.NextStep.Hint);
            w.EndObject();
        }
        else w.Key("nextStep").Null();
        w.Prop("catalogFailures", r.CatalogFailures);
        w.Prop("unmappedItems", r.UnmappedItems);

        w.Key("abilities").BeginArray();
        foreach (var a in r.Abilities)
        {
            w.BeginObject();
            w.Prop("field", a.Field).Prop("label", a.Label).Prop("owned", a.Owned);
            w.EndObject();
        }
        w.EndArray();

        foreach (var kind in new[] { "Tool", "Collectable", "Relic" })
        {
            var key = kind switch
            {
                "Tool" => "tools",
                "Collectable" => "collectables",
                _ => "relics"
            };
            w.Key(key).BeginObject();
            w.Prop("owned", r.Owned(kind)).Prop("total", r.Total(kind));
            w.Key("items").BeginArray();
            foreach (var i in r.Items.Where(x => x.Kind == kind))
            {
                w.BeginObject();
                w.Prop("id", i.Id).Prop("name", i.Display).Prop("owned", i.Owned);
                w.EndObject();
            }
            w.EndArray();
            w.EndObject();
        }

        w.Key("zones").BeginArray();
        foreach (var z in r.Zones)
        {
            w.BeginObject();
            w.Prop("zone", z.Zone).Prop("name", z.Name);
            w.Prop("total", z.Total).Prop("owned", z.Owned);
            w.Prop("isCurrent", z.IsCurrent);
            w.Key("missing").BeginArray();
            foreach (var m in z.Missing)
            {
                w.BeginObject();
                w.Prop("name", m.Display).Prop("id", m.Id).Prop("scene", m.Scene);
                w.EndObject();
            }
            w.EndArray();
            w.EndObject();
        }
        w.EndArray();

        w.EndObject();
        return w.ToString();
    }
}
