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
/// 游戏内叠加层。设计目标是"像游戏自己长出来的"，不是外挂面板：
///   - 用游戏的 TMP 中文字体（ChangeFontByLanguage.fontZH）
///   - 深色半透明底 + 细描边，贴近丝之歌的哥特石质风格
///   - 只在按 F8 时显示，默认不打扰
/// </summary>
public sealed class LedgerOverlay
{
    private readonly ManualLogSource _log;
    private GameSnapshot.Report? _report;
    private Route? _route;

    private GameObject? _root;
    private Canvas? _canvas;
    private TextMeshProUGUI? _title;
    private TextMeshProUGUI? _body;
    private TextMeshProUGUI? _hint;
    private TMP_FontAsset? _font;

    private bool _visible;
    private int _zoneIndex;

    // 丝之歌的配色：暗底、暖白字、青色高亮
    private static readonly Color BgColor = new(0.04f, 0.05f, 0.06f, 0.93f);
    private static readonly Color PanelColor = new(0.08f, 0.09f, 0.11f, 0.96f);
    private static readonly Color TextColor = new(0.88f, 0.86f, 0.80f, 1f);
    private static readonly Color DimColor = new(0.55f, 0.54f, 0.50f, 1f);
    private static readonly Color AccentColor = new(0.45f, 0.85f, 0.82f, 1f);
    private static readonly Color BorderColor = new(0.30f, 0.32f, 0.34f, 0.85f);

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
            // 字体可能要到进存档后才就绪，所以每次打开都重试一次
            if (_root == null)
            {
                _font = FindGameFont();
                Build();
            }
            else if (_font == null)
            {
                var f = FindGameFont();
                if (f != null)
                {
                    _font = f;
                    ApplyFont();
                }
            }

            if (_root == null) return;

            _visible = !_visible;
            _root.SetActive(_visible);
            if (_visible) Refresh();
        }
        catch (Exception e)
        {
            _log.LogError($"[ui] Toggle 失败: {e}");
            // 构建失败就把引用清掉，下次还能重建
            _root = null;
            _visible = false;
        }
    }

    /// <summary>开启自动换行。兼容新旧两种 TMP API。</summary>
    private void EnableWrapping(TMP_Text t)
    {
        var ty = t.GetType();

        // 新版：textWrappingMode = TextWrappingModes.Normal
        var pm = ty.GetProperty("textWrappingMode",
            BindingFlags.Public | BindingFlags.Instance);
        if (pm != null && pm.CanWrite)
        {
            try
            {
                var enumType = pm.PropertyType;
                foreach (var name in new[] { "Normal", "PreserveWhitespace" })
                {
                    var v = Enum.Parse(enumType, name, true);
                    pm.SetValue(t, v);
                    return;
                }
            }
            catch { }
        }

        // 旧版：enableWordWrapping = true
        var pw = ty.GetProperty("enableWordWrapping",
            BindingFlags.Public | BindingFlags.Instance);
        if (pw != null && pw.CanWrite)
        {
            try { pw.SetValue(t, true); } catch { }
        }
    }
    /// <summary>字体迟到时补上。</summary>
    private void ApplyFont()
    {
        if (_font == null || _root == null) return;
        foreach (var t in _root.GetComponentsInChildren<TextMeshProUGUI>(true))
            t.font = _font;
        _log.LogInfo($"[ui] 补用字体 {_font.name}");
    }

    // ---------- 构建 ----------

    private void Build()
    {
        try
        {
            _font ??= FindGameFont();

            _root = new GameObject("SilkLedgerOverlay");
            UnityEngine.Object.DontDestroyOnLoad(_root);

            _canvas = _root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32000;
            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            // 背板
            var bg = MakePanel(_root.transform, "Bg", BgColor);
            Stretch(bg, 0.18f, 0.10f, 0.82f, 0.90f);
            AddBorder(bg);
            // 标题
            _title = MakeText(bg.transform, "Title", "", 30, AccentColor, TextAlignmentOptions.TopLeft);
            Anchor(_title.rectTransform, 0.04f, 0.86f, 0.96f, 0.97f);

            // 分隔线
            var line = MakePanel(bg.transform, "Divider", new Color(0.30f, 0.32f, 0.34f, 0.6f));
            Anchor(line.transform, 0.04f, 0.848f, 0.96f, 0.852f);

            // 正文
            _body = MakeText(bg.transform, "Body", "", 18, TextColor, TextAlignmentOptions.TopLeft);
            Anchor(_body.rectTransform, 0.04f, 0.10f, 0.96f, 0.83f);
            _body.lineSpacing = 4f;
            _body.overflowMode = TextOverflowModes.Truncate;
            // 新版本 TMP 把 enableWordWrapping 换成 textWrappingMode 了，
            // 用反射设，两边都能兼容
            EnableWrapping(_body);

            // 底部提示
            _hint = MakeText(bg.transform, "Hint", "", 15, DimColor, TextAlignmentOptions.BottomLeft);
            Anchor(_hint.rectTransform, 0.04f, 0.015f, 0.96f, 0.075f);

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

    private TextMeshProUGUI MakeText(Transform parent, string name, string text,
                                     float size, Color color, TextAlignmentOptions align)
    {
        var go = new GameObject(name);
        go.transform.SetParent(parent, false);

        var t = go.AddComponent<TextMeshProUGUI>();
        t.text = text;
        t.fontSize = size;
        t.color = color;
        t.alignment = align;
        t.raycastTarget = false;

        if (_font != null) t.font = _font;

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

    /// <summary>
    /// 取游戏用过的中文字体，保证汉字不会变成方块。
    /// 按可靠性从高到低依次尝试：
    ///   1. FontManager.fallbacks 里的 TextMeshProFontFallback.font（游戏当前语言实际启用的字体）
    ///   2. 场景里任意 ChangeFontByLanguage.fontZH
    ///   3. 场景里任意 TMP_Text 的 font
    ///   4. TMP_Settings.defaultFontAsset
    /// </summary>
    private TMP_FontAsset? FindGameFont()
    {
        var asm = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");

        // 1) FontManager.fallbacks —— 最可靠，就是游戏当前渲染用的那份
        try
        {
            var tFM = asm?.GetType("FontManager", false);
            var inst = tFM?.GetProperty("instance",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            var fallbacks = inst != null
                ? tFM!.GetField("fallbacks",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(inst)
                : null;

            if (fallbacks is System.Collections.IEnumerable en)
            {
                foreach (var fb in en)
                {
                    if (fb == null) continue;
                    var f = fb.GetType().GetField("font",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f?.GetValue(fb) is TMP_FontAsset font && font != null)
                    {
                        _log.LogInfo($"[ui] 字体来源: FontManager.fallbacks → {font.name}");
                        return font;
                    }
                }
            }
        }
        catch (Exception e) { _log.LogWarning($"[ui] FontManager 路径失败: {e.Message}"); }

        // 2) ChangeFontByLanguage.fontZH
        try
        {
            var t = asm?.GetType("ChangeFontByLanguage", false);
            if (t != null)
            {
                foreach (var comp in UnityEngine.Object.FindObjectsOfType(t))
                {
                    var f = t.GetField("fontZH",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (f?.GetValue(comp) is TMP_FontAsset zh && zh != null)
                    {
                        _log.LogInfo($"[ui] 字体来源: ChangeFontByLanguage.fontZH → {zh.name}");
                        return zh;
                    }
                }
            }
        }
        catch (Exception e) { _log.LogWarning($"[ui] fontZH 路径失败: {e.Message}"); }

        // 3) 场景里任意 TMP 文本所用的字体
        try
        {
            foreach (var txt in UnityEngine.Object.FindObjectsOfType<TextMeshProUGUI>())
            {
                if (txt != null && txt.font != null)
                {
                    _log.LogInfo($"[ui] 字体来源: 场景 TMP 文本 → {txt.font.name}");
                    return txt.font;
                }
            }
        }
        catch (Exception e) { _log.LogWarning($"[ui] TMP 扫描失败: {e.Message}"); }

        // 4) TMP 默认
        try
        {
            if (TMP_Settings.defaultFontAsset != null)
            {
                _log.LogInfo($"[ui] 字体来源: TMP 默认 → {TMP_Settings.defaultFontAsset.name}");
                return TMP_Settings.defaultFontAsset;
            }
        }
        catch { }

        _log.LogWarning("[ui] 没找到可用字体，中文可能显示为方块");
        return null;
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
        catch (Exception e)
        {
            _log.LogError($"[ui] CycleZone 失败: {e}");
        }
    }

    public void Refresh()
    {
        if (_report == null || _title == null || _body == null || _hint == null) return;

        try
        {
            var r = _report;
            _title.text = r.ZoneName;
            _body.text = BuildBody(r);
            _hint.text = "F8 关闭　　Q/E 切换区域";
        }
        catch (Exception e)
        {
            _log.LogError($"[ui] Refresh 失败: {e}");
        }
    }

    private string BuildBody(GameSnapshot.Report r)
    {
        var sb = new System.Text.StringBuilder();

        // 第一段：当前区域
        sb.AppendLine($"<color=#8fdcd6>当前区域</color>　{r.ZoneName}　<color=#8c8a84>({r.Scene})</color>");
        sb.AppendLine();

        if (r.Zones.Count > 0)
        {
            var z = r.Zones[Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1)];
            var left = z.Total - z.Owned;
            sb.AppendLine($"<color=#8fdcd6>{z.Name}</color>　{z.Owned}/{z.Total}" +
                          (left > 0 ? $"　<color=#c9a227>还缺 {left}</color>" : "　<color=#6fae6f>已集齐</color>"));
            sb.AppendLine();

            if (z.Missing.Count > 0)
            {
                foreach (var m in z.Missing.Take(10))
                    sb.AppendLine("　· " + m);
                if (z.Missing.Count > 10)
                    sb.AppendLine($"　<color=#8c8a84>…还有 {z.Missing.Count - 10} 项</color>");
            }
            else
            {
                sb.AppendLine("　<color=#6fae6f>这个区域已经全部收齐了</color>");
            }

            // 有位置数据的物品才计入区域统计，其余单独提示，避免“总数偏小”误导
            if (r.UnmappedItems > 0)
                sb.AppendLine($"　<color=#5a5852>（另有 {r.UnmappedItems} 件缺位置数据，未计入）</color>");

            sb.AppendLine();
        }

        // 第二段：能力
        sb.AppendLine();
        sb.AppendLine($"<color=#8fdcd6>主线能力</color>　{r.Abilities.FindAll(a => a.Owned).Count}/{r.Abilities.Count}");
        sb.AppendLine();

        if (_route != null && _route.Count > 0)
        {
            sb.Append(_route.Render());
        }
        else
        {
            foreach (var a in r.Abilities)
            {
                sb.AppendLine(a.Owned
                    ? $"　<color=#6fae6f>✓</color> {a.Label}"
                    : $"　<color=#5a5852>○</color> {a.Label}");
            }
        }

        return sb.ToString();
    }
}
