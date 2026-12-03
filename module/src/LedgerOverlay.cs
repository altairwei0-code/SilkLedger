using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace SilkLedger;

/// <summary>
/// 游戏内叠加层。
///
/// 渲染层用 UnityEngine.UI.Text + 系统动态字体（游戏内 TMP 资源取不到，
/// 见开发的实测记录）。列表按行构建：每行一个 Text，可选一个 Image 图标。
/// 图标直接用游戏内存里的 Sprite，不依赖外部图片。
/// </summary>
public sealed class LedgerOverlay
{
    private readonly ManualLogSource _log;
    private GameSnapshot.Report? _report;
    private Route? _route;

    private GameObject? _root;
    private Canvas? _canvas;
    private Font? _font;

    private RectTransform? _headerArea;
    private RectTransform? _listArea;
    private RectTransform? _footerArea;

    private bool _visible;
    private int _zoneIndex;
    /// <summary>缺失列表的滚动起点（上下方向键控制）。</summary>
    private int _scroll;

    private const float RowHeight = 38f;
    private const float IconSize = 34f;
    /// <summary>
    /// 缺失列表一次显示几条。面板高度固定 707px（0.20–0.855），列表区约 598px，
    /// 一行 38px → 最多 15 行。留给区域头/滚动提示/能力段的空间后取 5。
    /// 之前是 6，加上滚动提示行会溢出到框外。
    /// </summary>
    private const int MissingRows = 5;

    private static readonly Color BgColor = new(0.03f, 0.04f, 0.05f, 0.50f);
    private static readonly Color TextColor = new(0.93f, 0.91f, 0.85f, 1f);
    private static readonly Color DimColor = new(0.65f, 0.63f, 0.58f, 1f);
    private static readonly Color AccentColor = new(0.52f, 0.90f, 0.86f, 1f);
    private static readonly Color BorderColor = new(0.35f, 0.38f, 0.40f, 0.40f);

    public LedgerOverlay(ManualLogSource log) => _log = log;

    /// <summary>重载前清理自己建的 UI 对象，避免重复叠加。</summary>
    public void Dispose()
    {
        try
        {
            if (_root != null)
            {
                UnityEngine.Object.Destroy(_root);
                _root = null;
            }
            _visible = false;
        }
        catch { }
    }

    public void SetReport(GameSnapshot.Report r) => _report = r;

    public void SetRoute(Route? route)
    {
        _route = route;
        if (route != null && _report != null) route.Evaluate(_report.Abilities);
    }

    public bool IsShown => _visible && _root != null;

    public void Toggle()
    {
        try
        {
            if (_root == null)
            {
                _font = FindSystemFont();
                Build();
            }

            if (_root == null) return;

            _visible = !_visible;
            _root.SetActive(_visible);
            if (_visible) Refresh();
        }
        catch (Exception e)
        {
            _log.LogError($"[ui] Toggle 失败: {e}");
            _root = null;
            _visible = false;
        }
    }

    // ---------- 字体 ----------

    private Font? FindSystemFont()
    {
        var candidates = new[]
        {
            "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑",
            "SimHei", "黑体", "SimSun", "宋体",
            "Noto Sans CJK SC", "Arial Unicode MS", "Arial",
        };

        try
        {
            var installed = Font.GetOSInstalledFontNames() ?? Array.Empty<string>();
            foreach (var want in candidates)
            {
                var hit = installed.FirstOrDefault(n =>
                    string.Equals(n, want, StringComparison.OrdinalIgnoreCase));
                if (hit != null)
                {
                    var f = Font.CreateDynamicFontFromOSFont(hit, 16);
                    if (f != null)
                    {
                        _log.LogInfo($"[ui] 字体来源: 系统字体 {hit}");
                        return f;
                    }
                }
            }
        }
        catch (Exception e) { _log.LogWarning($"[ui] 枚举系统字体失败: {e.Message}"); }

        foreach (var want in candidates)
        {
            try
            {
                var f = Font.CreateDynamicFontFromOSFont(want, 16);
                if (f != null)
                {
                    _log.LogInfo($"[ui] 字体来源: 直接创建 {want}");
                    return f;
                }
            }
            catch { }
        }

        try
        {
            var builtin = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (builtin != null) { _log.LogInfo("[ui] 字体来源: Unity 内置 Arial"); return builtin; }
        }
        catch { }

        _log.LogError("[ui] 连系统字体都取不到");
        return null;
    }

    // ---------- 构建 ----------

    private void Build()
    {
        try
        {
            _root = new GameObject("SilkLedgerOverlay");
            UnityEngine.Object.DontDestroyOnLoad(_root);

            _canvas = _root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32000;

            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            var bg = MakePanel(_root.transform, "Bg", BgColor);
            Anchor(bg, 0.625f, 0.20f, 0.972f, 0.855f);
            AddBorder(bg);

            // 三个纵向区域：标题 / 列表 / 底栏
            _headerArea = MakeArea(bg.transform, "Header", 0.035f, 0.935f, 0.975f, 0.99f);
            _listArea = MakeArea(bg.transform, "List", 0.035f, 0.075f, 0.975f, 0.92f);
            _footerArea = MakeArea(bg.transform, "Footer", 0.035f, 0.008f, 0.975f, 0.062f);

            _root.SetActive(false);
            _visible = false;

            _log.LogInfo($"[ui] 叠加层已构建，字体={(_font == null ? "未取到" : _font.name)}");
        }
        catch (Exception e)
        {
            _log.LogError($"[ui] 构建失败: {e}");
            _root = null;
        }
    }

    private GameObject MakePanel(Transform parent, string name, Color color)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = color;
        img.raycastTarget = false;
        return go;
    }

    private void AddBorder(GameObject go)
    {
        var outline = go.AddComponent<Outline>();
        outline.effectColor = BorderColor;
        outline.effectDistance = new Vector2(1.5f, -1.5f);
    }

    /// <summary>建一个纵向容器，子元素按行堆叠。</summary>
    private RectTransform MakeArea(Transform parent, string name, float x0, float y0, float x1, float y1)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);
        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(x0, y0);
        rt.anchorMax = new Vector2(x1, y1);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        return rt;
    }

    private static void Anchor(GameObject go, float x0, float y0, float x1, float y1)
    {
        var rt = go.GetComponent<RectTransform>() ?? go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(x0, y0);
        rt.anchorMax = new Vector2(x1, y1);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    /// <summary>在容器顶部按序号放一行文本。返回占用的高度。</summary>
    private Text AddRow(RectTransform parent, int index, string content, int size,
                        Color color, float indent = 0f)
    {
        var go = new GameObject("Row" + index);
        go.transform.SetParent(parent, false);

        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(indent, -index * RowHeight);
        rt.sizeDelta = new Vector2(-indent, RowHeight);

        var t = go.AddComponent<Text>();
        t.font = _font;
        t.fontSize = size;
        t.color = color;
        t.alignment = TextAnchor.MiddleLeft;
        t.raycastTarget = false;
        t.supportRichText = true;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.text = content;

        return t;
    }

    /// <summary>在已建好的行左侧放一个图标。</summary>
    private void AddIcon(RectTransform parent, int index, Sprite sprite, float indent = 0f)
    {
        if (sprite == null) return;

        var go = new GameObject("Icon" + index);
        go.transform.SetParent(parent, false);

        var rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 1f);
        rt.anchoredPosition = new Vector2(indent, -index * RowHeight - (RowHeight - IconSize) * 0.5f);
        rt.sizeDelta = new Vector2(IconSize, IconSize);

        var img = go.AddComponent<Image>();
        img.sprite = sprite;
        img.preserveAspect = true;
        img.raycastTarget = false;
    }

    private void ClearArea(RectTransform area)
    {
        if (area == null) return;
        for (var i = area.childCount - 1; i >= 0; i--)
            UnityEngine.Object.Destroy(area.GetChild(i).gameObject);
    }

    // ---------- 刷新 ----------

    public void CycleZone(int delta)
    {
        try
        {
            if (_report == null || _report.Zones.Count == 0) return;
            _zoneIndex = (_zoneIndex + delta + _report.Zones.Count) % _report.Zones.Count;
            _scroll = 0;   // 换区域重新从头看
            Refresh();
        }
        catch (Exception e) { _log.LogError($"[ui] CycleZone 失败: {e}"); }
    }

    /// <summary>上下滚动缺失列表。别让列表滚过头，最后一条要能停在窗口底部。</summary>
    public void ScrollMissing(int delta)
    {
        try
        {
            if (_report == null || _report.Zones.Count == 0) return;

            var z = _report.Zones[Mathf.Clamp(_zoneIndex, 0, _report.Zones.Count - 1)];
            var max = Mathf.Max(0, z.Missing.Count - MissingRows);
            var next = Mathf.Clamp(_scroll + delta, 0, max);
            if (next == _scroll) return;

            _scroll = next;
            Refresh();
        }
        catch (Exception e) { _log.LogError($"[ui] ScrollMissing 失败: {e}"); }
    }

    /// <summary>当前位置/总量，写进标题右边，比如「3/20」。</summary>
    private string ZoneCounter(GameSnapshot.Report r) =>
        r.Zones.Count == 0 ? "" : $"{Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1) + 1}/{r.Zones.Count}";

    public void Refresh()
    {
        if (_report == null || _headerArea == null || _listArea == null || _footerArea == null) return;

        try
        {
            var r = _report;

            ClearArea(_headerArea);
            ClearArea(_listArea);
            ClearArea(_footerArea);

            // 标题：区域名 + 右侧「3/20」
            AddRow(_headerArea, 0, r.ZoneName, 26, AccentColor);
            var counter = ZoneCounter(r);
            if (counter.Length > 0)
            {
                var c = AddRow(_headerArea, 0, counter, 16, DimColor);
                c.alignment = TextAnchor.MiddleRight;
            }

            var row = 0;

            // 当前区域进度
            if (r.Zones.Count > 0)
            {
                var z = r.Zones[Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1)];
                var left = z.Total - z.Owned;
                var tail = left > 0
                    ? $"  <color=#c9a227>还缺 {left}</color>"
                    : "  <color=#6fae6f>已集齐</color>";

                AddRow(_listArea, row++, $"{z.Name}  {z.Owned}/{z.Total}{tail}", 19, TextColor);

                // 滚动窗口：_scroll 由上下方向键推动
                var from = Mathf.Clamp(_scroll, 0, Mathf.Max(0, z.Missing.Count - 1));
                var shown = z.Missing.Skip(from).Take(MissingRows).ToList();

                // 同一区域里若有同名物品（遗物常见：白愈厅有 2 个「圣咏诫律」），
                // 在后面补场景名区分，否则两行长得一模一样，不知道去哪找哪个。
                var dupNames = shown.GroupBy(m => m.Display)
                                    .Where(g => g.Count() > 1)
                                    .Select(g => g.Key)
                                    .ToHashSet();

                foreach (var m in shown)
                {
                    var label = m.Display;
                    if (dupNames.Contains(label) && !string.IsNullOrEmpty(m.Scene))
                        label += $"  <color=#8a8578>({m.Scene})</color>";

                    AddIcon(_listArea, row, m.Icon, 2f);
                    AddRow(_listArea, row++, "        " + label, 19, TextColor);
                }

                // 显示「第几条 / 共几条」，有滚动时提示用方向键
                if (z.Missing.Count > MissingRows)
                {
                    var end = Mathf.Min(from + MissingRows, z.Missing.Count);
                    AddRow(_listArea, row++,
                           $"        {from + 1}–{end} / 共 {z.Missing.Count}   （↑↓ 滚动）",
                           15, DimColor);
                }

                if (r.UnmappedItems > 0)
                    AddRow(_listArea, row++, $"  另有 {r.UnmappedItems} 件无位置，未计入区域", 15, DimColor);

                row++; // 空行
            }

            // 主线能力
            var owned = r.Abilities.FindAll(a => a.Owned).Count;
            AddRow(_listArea, row++, $"主线能力  {owned}/{r.Abilities.Count}", 19, AccentColor);

            if (_route != null && _route.Count > 0)
            {
                var nextShown = false;
                // 4 步：能力段一共 5 行（标题 + 4），再多就压到缺失列表
                foreach (var step in _route.Steps.Take(4))
                {
                    if (step.Owned)
                    {
                        AddRow(_listArea, row++, "✓ " + step.Name, 18, new Color(0.44f, 0.68f, 0.44f));
                        continue;
                    }

                    if (!nextShown)
                    {
                        nextShown = true;
                        AddRow(_listArea, row++, "▶ " + step.Name + "  " + ZoneNames.Of(step.Zone), 18,
                               new Color(0.88f, 0.83f, 0.54f));
                        if (!string.IsNullOrEmpty(step.Hint))
                            AddRow(_listArea, row++, "   " + step.Hint, 15, DimColor);
                    }
                    else
                    {
                        AddRow(_listArea, row++, "○ " + step.Name, 18, new Color(0.35f, 0.35f, 0.32f));
                    }
                }
            }
            else
            {
                foreach (var a in r.Abilities)
                {
                    var mark = a.Owned ? "✓ " : "○ ";
                    var col = a.Owned ? new Color(0.44f, 0.68f, 0.44f) : new Color(0.35f, 0.35f, 0.32f);
                    AddRow(_listArea, row++, mark + a.Label, 13, col);
                }
            }

            AddRow(_footerArea, 0, "F8 关闭    ← → 换区域    ↑ ↓ 滚动列表", 15, DimColor);
        }
        catch (Exception e)
        {
            _log.LogError($"[ui] Refresh 失败: {e}");
        }
    }
}
