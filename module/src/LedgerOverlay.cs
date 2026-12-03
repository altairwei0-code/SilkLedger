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
    /// <summary>
    /// 光标位置（缺失列表里的绝对下标）。↑↓ 移动它，滚动窗口跟着它走。
    /// -1 表示没有光标（列表为空，或还没按下过方向键）。
    /// </summary>
    private int _cursor = -1;
    /// <summary>已确认追踪的条目下标。-1 表示没确认。</summary>
    private int _tracked = -1;
    /// <summary>
    /// 光标是否落在能力段（true）还是区域物品段（false）。
    /// 两部分拼成一个列表，↑↓ 可以一路选过去，不用翻页。
    /// </summary>
    private bool _onAbility;
    /// <summary>视图窗口顶部对应的条目下标。由光标推动，不单独控制。</summary>
    private int _viewTop;
    /// <summary>追踪信息，由外部（Module）在有地图时算好塞进来。</summary>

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

    /// <summary>设定主线流程表。</summary>
    public void SetRoute(Route? route)
    {
        _route = route;
        if (route != null && _report != null) route.Evaluate(_report.Abilities);
    }

    public bool IsShown => _visible && _root != null;

    /// <summary>
    /// 外部强制设置显示状态（地图打开时自动亮出面板用）。
    /// 和 Toggle 的区别：这个是幂等的，重复调用同值不做事。
    /// </summary>
    public void SetVisible(bool on)
    {
        try
        {
            if (_visible == on && _root != null) return;

            if (_root == null)
            {
                _font = FindSystemFont();
                Build();
            }
            if (_root == null) return;

            _visible = on;
            _root.SetActive(on);
            if (on) Refresh();
        }
        catch (Exception e)
        {
            _log.LogError($"[ui] SetVisible 失败: {e}");
            _root = null;
            _visible = false;
        }
    }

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
            if (_visible) AutoSelectFirst();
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

    /// <summary>
    /// 面板刚打开时，光标默认落在第一条缺失物品上。
    /// 这样打开地图立刻就有追踪，不用先按方向键。
    /// </summary>
    private void AutoSelectFirst()
    {
        try
        {
            if (_report == null) return;

            var total = RowCount();
            if (total == 0) { _cursor = -1; _tracked = -1; _onAbility = false; return; }

            if (_cursor < 0 || _cursor >= total) _cursor = 0;
            _viewTop = 0;
            _tracked = _cursor;
            _onAbility = _cursor >= ZoneItemCount();
        }
        catch { }
    }

    /// <summary>← → 换区域。光标和追踪都重置到新区域。</summary>
    public void CycleZone(int delta)
    {
        try
        {
            if (_report == null || _report.Zones.Count == 0) return;

            _zoneIndex = (_zoneIndex + delta + _report.Zones.Count) % _report.Zones.Count;
            _cursor = -1;
            _tracked = -1;
            _viewTop = 0;
            _onAbility = false;
            AutoSelectFirst();
            Refresh();
        }
        catch (Exception e) { _log.LogError($"[ui] CycleZone 失败: {e}"); }
    }

    /// <summary>
    /// ↑↓ 移动光标。光标是绝对下标，视图窗口跟着它滚动，
    /// 所以一条一条按到底就能看完全部，不用另外的滚动键。
    /// </summary>
    public void MoveCursor(int delta)
    {
        try
        {
            var total = RowCount();
            if (total == 0) { _cursor = -1; Refresh(); return; }

            if (_cursor < 0) _cursor = 0;
            else
            {
                var next = _cursor + delta;
                // 到头就停，不循环
                if (next < 0 || next >= total) return;
                _cursor = next;
            }

            EnsureCursorVisible(total);
            _tracked = _cursor;
            _onAbility = _cursor >= ZoneItemCount();
            Refresh();
        }
        catch (Exception e) { _log.LogError($"[ui] MoveCursor 失败: {e}"); }
    }

    /// <summary>让光标落在可见窗口内，必要时推窗口。</summary>
    private void EnsureCursorVisible(int total)
    {
        if (_cursor < 0) return;
        if (_cursor < _viewTop) _viewTop = _cursor;
        else if (_cursor >= _viewTop + MissingRows) _viewTop = _cursor - MissingRows + 1;
        _viewTop = Mathf.Clamp(_viewTop, 0, Mathf.Max(0, total - MissingRows));
    }

    /// <summary>Enter：确认追踪光标所在的那一条。</summary>
    public void ConfirmTrack()
    {
        try
        {
            if (_report == null || _report.Zones.Count == 0) return;
            var z = _report.Zones[Mathf.Clamp(_zoneIndex, 0, _report.Zones.Count - 1)];
            if (_cursor < 0 || _cursor >= z.Missing.Count) return;

            // 再按一次同一条 = 取消
            _tracked = _tracked == _cursor ? -1 : _cursor;
            Refresh();
        }
        catch (Exception e) { _log.LogError($"[ui] ConfirmTrack 失败: {e}"); }
    }

    /// <summary>
    /// 光标移动时同步追踪目标。
    /// 主人希望「指引和地图一起出现」，不该再要求手动 Enter 一次——
    /// 停在哪一条就追哪一条。
    /// </summary>
    public void SyncTrackedToCursor()
    {
        _tracked = _cursor;
    }

    /// <summary>已确认追踪的条目 ID；没有就 null。</summary>
    public string? TrackedItemId
    {
        get
        {
            if (_report == null || _tracked < 0 || _report.Zones.Count == 0) return null;
            var z = _report.Zones[Mathf.Clamp(_zoneIndex, 0, _report.Zones.Count - 1)];
            return _tracked < z.Missing.Count ? z.Missing[_tracked].Id : null;
        }
    }

    /// <summary>当前位置/总量，写进标题右边，比如「3/20」。</summary>
    private string ZoneCounter(GameSnapshot.Report r) =>
        r.Zones.Count == 0 ? "" : $"{Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1) + 1}/{r.Zones.Count}";

    /// <summary>当前区域的缺失物品条数。</summary>
    private int ZoneItemCount()
    {
        if (_report == null || _report.Zones.Count == 0) return 0;
        return _report.Zones[Mathf.Clamp(_zoneIndex, 0, _report.Zones.Count - 1)].Missing.Count;
    }

    /// <summary>未获得的能力条数。</summary>
    private int PendingAbilityCount() =>
        _route?.Steps.Count(s => !s.Owned) ?? 0;

    /// <summary>统一列表总行数 = 区域物品 + 未获得能力。</summary>
    private int RowCount() => ZoneItemCount() + PendingAbilityCount();

    /// <summary>未获得的能力列表（按主线顺序）。</summary>
    private List<Route.Step> PendingAbilities() =>
        _route?.Steps.Where(s => !s.Owned).ToList() ?? new List<Route.Step>();

    /// <summary>光标落在能力段时返回该步骤；落在物品段返回 null。</summary>
    public Route.Step? TrackedAbility
    {
        get
        {
            if (!_onAbility || _route == null || _tracked < 0) return null;
            var pending = PendingAbilities();
            var i = _tracked - ZoneItemCount();
            return i >= 0 && i < pending.Count ? pending[i] : null;
        }
    }

    public void Refresh()
    {
        if (_report == null || _headerArea == null || _listArea == null || _footerArea == null) return;

        try
        {
            var r = _report;

            // 报告刚刷新时（换区域/换场景）光标可能失效，兜一下
            if (r.Zones.Count > 0)
            {
                var zc = r.Zones[Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1)];
                if (zc.Missing.Count > 0 && (_cursor < 0 || _cursor >= zc.Missing.Count))
                    AutoSelectFirst();
            }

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

            // 统一列表：当前区域的缺失物品 + 未获得的能力，光标一路选下去
            var zoneItems = r.Zones.Count == 0
                ? new List<GameSnapshot.ItemState>()
                : r.Zones[Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1)].Missing;
            var abilities = PendingAbilities();
            var total = zoneItems.Count + abilities.Count;

            var from = Mathf.Clamp(_viewTop, 0, Mathf.Max(0, total - 1));

            // ---- 区域进度头 ----
            if (r.Zones.Count > 0)
            {
                var z = r.Zones[Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1)];
                var left = z.Total - z.Owned;
                var tail2 = left > 0
                    ? $"  <color=#c9a227>还缺 {left}</color>"
                    : "  <color=#6fae6f>已集齐</color>";
                AddRow(_listArea, row++, $"{z.Name}  {z.Owned}/{z.Total}{tail2}", 19, TextColor);
            }

            // 同区域重名物品（白愈厅 2 个「圣咏诫律」）加场景名区分
            var dupNames = zoneItems.GroupBy(m => m.Display)
                                    .Where(g => g.Count() > 1)
                                    .Select(g => g.Key)
                                    .ToHashSet();

            var shownEnd = Mathf.Min(from + MissingRows, total);
            for (var idx = from; idx < shownEnd; idx++)
            {
                var isCursor = idx == _cursor;
                var isTracked = idx == _tracked;

                if (idx < zoneItems.Count)
                {
                    // ---- 物品行 ----
                    var m = zoneItems[idx];
                    var label = m.Display;
                    if (dupNames.Contains(label) && !string.IsNullOrEmpty(m.Scene))
                        label += $"  <color=#8a8578>({m.Scene})</color>";

                    label = isTracked ? "<color=#7fe0b8>▶</color> " + label
                          : isCursor  ? "<color=#e8d98a>▸</color> " + label
                                      : "   " + label;

                    AddIcon(_listArea, row, m.Icon, 2f);
                    AddRow(_listArea, row++, "        " + label, 19,
                           isTracked ? new Color(0.62f, 0.93f, 0.78f)
                                     : isCursor ? new Color(0.98f, 0.94f, 0.80f)
                                                : TextColor);
                }
                else
                {
                    // ---- 能力行 ----
                    var a = abilities[idx - zoneItems.Count];
                    var where = ZoneNames.Of(a.Zone);
                    var label = $"{a.Name}   <color=#8a8578>{where}</color>";

                    label = isTracked ? "<color=#7fe0b8>▶</color> " + label
                          : isCursor  ? "<color=#e8d98a>▸</color> " + label
                                      : "   " + label;

                    AddRow(_listArea, row++, "     " + label, 19,
                           isTracked ? new Color(0.62f, 0.93f, 0.78f)
                                     : isCursor ? new Color(0.98f, 0.94f, 0.80f)
                                                : new Color(0.72f, 0.72f, 0.68f));
                }
            }

            if (total > MissingRows)
                AddRow(_listArea, row++, $"        {from + 1}–{shownEnd} / 共 {total}", 15, DimColor);

            if (r.UnmappedItems > 0)
                AddRow(_listArea, row++, $"  另有 {r.UnmappedItems} 件无位置，未计入区域", 15, DimColor);

            AddRow(_footerArea, 0, "F8 关闭   ←→ 换区域   ↑↓ 选择", 14, DimColor);
        }
        catch (Exception e)
        {
            _log.LogError($"[ui] Refresh 失败: {e}");
        }
    }
}
