using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SilkLedger;

/// <summary>
/// 游戏内叠加层。
///
/// 实测结论（日志为证）：本作场景里 TMP 资源始终取不到——
///   FontManager.fallbacks 无字体、TMP_Text.font 为 null、
///   Resources 里 TMP_FontAsset 为 0、TMP_Settings 抛 NRE。
/// 所以渲染层改用 UnityEngine.UI.Text + 系统动态字体（微软雅黑），
/// 不再依赖游戏内部字体资源。TMP 只作为可选增强。
/// </summary>
public sealed class LedgerOverlay
{
    private readonly ManualLogSource _log;
    private GameSnapshot.Report? _report;
    private Route? _route;

    private GameObject? _root;
    private Canvas? _canvas;
    private Text? _title;
    private Text? _body;
    private Text? _hint;
    private Font? _font;

    private bool _visible;
    private int _zoneIndex;

    // 暗底半透明，能看清字又能透出画面
    private static readonly Color BgColor = new(0.03f, 0.04f, 0.05f, 0.50f);
    private static readonly Color TextColor = new(0.93f, 0.91f, 0.85f, 1f);
    private static readonly Color DimColor = new(0.65f, 0.63f, 0.58f, 1f);
    private static readonly Color AccentColor = new(0.52f, 0.90f, 0.86f, 1f);
    private static readonly Color BorderColor = new(0.35f, 0.38f, 0.40f, 0.40f);

    public LedgerOverlay(ManualLogSource log) => _log = log;

    public void SetReport(GameSnapshot.Report r) => _report = r;

    public void SetRoute(Route? route)
    {
        _route = route;
        if (route != null && _report != null) route.Evaluate(_report.Abilities);
    }

    public bool IsShown => _visible && _root != null;

    public string FontStatus => _font == null ? "未取到" : _font.name;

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

    /// <summary>用系统字体，中文一定能显示。</summary>
    private Font? FindSystemFont()
    {
        // Windows 常见中文字体，按优先级
        var candidates = new[]
        {
            "Microsoft YaHei UI", "Microsoft YaHei", "微软雅黑",
            "SimHei", "黑体", "SimSun", "宋体",
            "Noto Sans CJK SC", "Source Han Sans SC",
            "Arial Unicode MS", "Arial",
        };

        // 1) 系统已装字体列表里找
        try
        {
            var installed = Font.GetOSInstalledFontNames() ?? Array.Empty<string>();
            _log.LogInfo($"[ui] 系统字体 {installed.Length} 个");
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

        // 2) 直接按名字创建（不做枚举，某些环境枚举会失败）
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

        // 3) Unity 内置 Arial
        try
        {
            var builtin = Resources.GetBuiltinResource<Font>("Arial.ttf");
            if (builtin != null)
            {
                _log.LogInfo("[ui] 字体来源: Unity 内置 Arial");
                return builtin;
            }
        }
        catch (Exception e) { _log.LogWarning($"[ui] 内置 Arial 失败: {e.Message}"); }

        // 4) LegacyRuntime
        try
        {
            var legacy = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (legacy != null)
            {
                _log.LogInfo("[ui] 字体来源: LegacyRuntime");
                return legacy;
            }
        }
        catch { }

        _log.LogError("[ui] 连系统字体都取不到，面板将无文字");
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

            // 背板：靠右上，不遮住角色
            var bg = MakePanel(_root.transform, "Bg", BgColor);
            Stretch(bg, 0.615f, 0.18f, 0.968f, 0.845f);
            AddBorder(bg);

            _title = MakeText(bg.transform, "Title", 20, AccentColor, TextAnchor.UpperLeft);
            Anchor(_title.rectTransform, 0.06f, 0.925f, 0.96f, 0.985f);

            var line = MakePanel(bg.transform, "Divider", new Color(0.35f, 0.38f, 0.40f, 0.30f));
            Anchor(line.transform, 0.06f, 0.915f, 0.94f, 0.918f);

            _body = MakeText(bg.transform, "Body", 14, TextColor, TextAnchor.UpperLeft);
            Anchor(_body.rectTransform, 0.06f, 0.08f, 0.94f, 0.905f);
            _body.lineSpacing = 1f;
            _body.horizontalOverflow = HorizontalWrapMode.Wrap;
            _body.verticalOverflow = VerticalWrapMode.Truncate;

            _hint = MakeText(bg.transform, "Hint", 11, DimColor, TextAnchor.LowerLeft);
            Anchor(_hint.rectTransform, 0.06f, 0.012f, 0.94f, 0.065f);

            _root.SetActive(false);
            _visible = false;

            _log.LogInfo($"[ui] 叠加层已构建，字体={FontStatus}");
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

    private Text MakeText(Transform parent, string name, int size, Color color, TextAnchor anchor)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);

        var t = go.AddComponent<Text>();
        t.font = _font;
        t.fontSize = size;
        t.color = color;
        t.alignment = anchor;
        t.raycastTarget = false;
        t.supportRichText = true;
        t.horizontalOverflow = HorizontalWrapMode.Wrap;

        var rt = t.rectTransform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;

        return t;
    }

    private static void Stretch(GameObject go, float x0, float y0, float x1, float y1)
    {
        var rt = go.GetComponent<RectTransform>();
        if (rt == null) rt = go.AddComponent<RectTransform>();
        rt.anchorMin = new Vector2(x0, y0);
        rt.anchorMax = new Vector2(x1, y1);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    private static void Anchor(Component c, float x0, float y0, float x1, float y1)
    {
        var rt = c.GetComponent<RectTransform>();
        if (rt == null) return;
        rt.anchorMin = new Vector2(x0, y0);
        rt.anchorMax = new Vector2(x1, y1);
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
    }

    // ---------- 刷新 ----------

    public void CycleZone(int delta)
    {
        try
        {
            if (_report == null || _report.Zones.Count == 0) return;
            _zoneIndex = (_zoneIndex + delta + _report.Zones.Count) % _report.Zones.Count;
            Refresh();
        }
        catch (Exception e) { _log.LogError($"[ui] CycleZone 失败: {e}"); }
    }

    public void Refresh()
    {
        if (_report == null || _title == null || _body == null || _hint == null) return;

        try
        {
            var r = _report;
            _title.text = r.ZoneName;
            _body.text = BuildBody(r);
            _hint.text = "F8 关闭　　← → 切换区域";
        }
        catch (Exception e)
        {
            _log.LogError($"[ui] Refresh 失败: {e}");
        }
    }

    private string BuildBody(GameSnapshot.Report r)
    {
        var sb = new System.Text.StringBuilder();

        sb.AppendLine($"<color=#8fdcd6>当前区域</color>  {r.ZoneName}  <color=#8c8a84>({r.Scene})</color>");
        sb.AppendLine();

        if (r.Zones.Count > 0)
        {
            var z = r.Zones[Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1)];
            var left = z.Total - z.Owned;

            var tail = left > 0
                ? $"<color=#c9a227>还缺 {left}</color>"
                : "<color=#6fae6f>已集齐</color>";
            sb.AppendLine($"<color=#8fdcd6>{z.Name}</color>  {z.Owned}/{z.Total}  {tail}");
            sb.AppendLine();

            if (z.Missing.Count > 0)
            {
                foreach (var m in z.Missing.Take(8))
                    sb.AppendLine(" · " + m);
                if (z.Missing.Count > 8)
                    sb.AppendLine($"<color=#8c8a84> …还有 {z.Missing.Count - 8} 项</color>");
            }
            else
            {
                sb.AppendLine("<color=#6fae6f> 这个区域已经全部收齐了</color>");
            }

            if (r.UnmappedItems > 0)
                sb.AppendLine($"<color=#5a5852> (另有 {r.UnmappedItems} 件缺位置数据)</color>");

            sb.AppendLine();
        }

        var owned = r.Abilities.FindAll(a => a.Owned).Count;
        sb.AppendLine($"<color=#8fdcd6>主线能力</color>  {owned}/{r.Abilities.Count}");
        sb.AppendLine();

        if (_route != null && _route.Count > 0)
        {
            sb.Append(_route.Render(7, false));
        }
        else
        {
            foreach (var a in r.Abilities)
                sb.AppendLine(a.Owned
                    ? $"<color=#6fae6f>✓</color> {a.Label}"
                    : $"<color=#5a5852>○</color> {a.Label}");
        }

        return sb.ToString();
    }
}
