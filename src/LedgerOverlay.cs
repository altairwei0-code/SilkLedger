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
    private bool _asciiFallback;

    // 丝之歌配色：暗底、暖白字、青色高亮。
    // alpha 压到 0.5 左右，能看清字但不至于挡住游戏画面。
    private static readonly Color BgColor = new(0.03f, 0.04f, 0.05f, 0.50f);
    private static readonly Color PanelColor = new(0.08f, 0.09f, 0.11f, 0.55f);
    private static readonly Color TextColor = new(0.92f, 0.90f, 0.84f, 1f);
    private static readonly Color DimColor = new(0.62f, 0.60f, 0.56f, 1f);
    private static readonly Color AccentColor = new(0.48f, 0.88f, 0.85f, 1f);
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

            // 背板：靠右、窄，只占右上角一块，不遮住画面中央和角色
            var bg = MakePanel(_root.transform, "Bg", BgColor);
            Stretch(bg, 0.615f, 0.18f, 0.968f, 0.845f);
            AddBorder(bg);

            // 标题
            _title = MakeText(bg.transform, "Title", "", 20, AccentColor, TextAlignmentOptions.TopLeft);
            Anchor(_title.rectTransform, 0.06f, 0.92f, 0.96f, 0.985f);

            // 分隔线
            var line = MakePanel(bg.transform, "Divider", new Color(0.35f, 0.38f, 0.40f, 0.30f));
            Anchor(line.transform, 0.06f, 0.912f, 0.94f, 0.915f);

            // 正文
            _body = MakeText(bg.transform, "Body", "", 14, TextColor, TextAlignmentOptions.TopLeft);
            Anchor(_body.rectTransform, 0.06f, 0.075f, 0.94f, 0.902f);
            _body.lineSpacing = 1f;
            _body.overflowMode = TextOverflowModes.Truncate;
            // 新版本 TMP 把 enableWordWrapping 换成 textWrappingMode 了，
            // 用反射设，两边都能兼容
            EnableWrapping(_body);

            // 底部提示
            _hint = MakeText(bg.transform, "Hint", "", 11, DimColor, TextAlignmentOptions.BottomLeft);
            Anchor(_hint.rectTransform, 0.06f, 0.012f, 0.94f, 0.065f);

            _root.SetActive(false);
            _visible = false;

            _log.LogInfo($"[ui] 叠加层已构建，字体={FontStatus}");

            // 字体完全取不到时，中文必然不显示。宁可显示拼音/英文，
            // 也不能给一个空白面板
            if (_font == null)
            {
                _asciiFallback = true;
                _log.LogWarning("[ui] 启用 ASCII 降级模式（面板将显示英文标签）");
            }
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
    /// 按可靠性从高到低依次尝试，每一步都记日志方便排查：
    ///   1. FontManager.fallbacks 里的 TextMeshProFontFallback.font
    ///   2. 场景里任意 TMP_Text 正在用的 font（HUD 文字一定用对了字体）
    ///   3. Resources.FindObjectsOfTypeAll&lt;TMP_FontAsset&gt;() 里挑中文字体
    ///   4. ChangeFontByLanguage.fontZH
    ///   5. TMP_Settings.defaultFontAsset
    /// </summary>
    private TMP_FontAsset? FindGameFont()
    {
        var asm = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");

        // 1) FontManager.fallbacks
        try
        {
            var tFM = asm?.GetType("FontManager", false);
            var inst = tFM?.GetField("instance",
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
                _log.LogInfo("[ui] FontManager.fallbacks 存在但无可用字体");
            }
            else _log.LogInfo("[ui] FontManager.fallbacks 为空");
        }
        catch (Exception e) { _log.LogWarning($"[ui] FontManager 路径失败: {e.Message}"); }

        // 2) 场景里任意 TMP_Text（含未激活的）正在用的字体
        try
        {
            var all = Resources.FindObjectsOfTypeAll<TMP_Text>();
            foreach (var txt in all)
            {
                if (txt == null) continue;
                var f = txt.font;
                if (f != null)
                {
                    _log.LogInfo($"[ui] 字体来源: 场景 TMP_Text({txt.name}) → {f.name}");
                    return f;
                }
            }
            _log.LogInfo($"[ui] 场景里 TMP_Text 共 {all?.Length ?? 0} 个，都没设字体");
        }
        catch (Exception e) { _log.LogWarning($"[ui] TMP_Text 扫描失败: {e.Message}"); }

        // 3) 所有已加载的 TMP_FontAsset，优先挑中文字体
        try
        {
            var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            _log.LogInfo($"[ui] 已加载 TMP_FontAsset 共 {fonts?.Length ?? 0} 个");
            if (fonts != null && fonts.Length > 0)
            {
                TMP_FontAsset? fallbackPick = null;
                foreach (var f in fonts)
                {
                    if (f == null) continue;
                    var n = f.name.ToLowerInvariant();
                    if (n.Contains("zh") || n.Contains("chinese") || n.Contains("_sc") || n.Contains("cn"))
                    {
                        _log.LogInfo($"[ui] 字体来源: 中文字体资产 → {f.name}");
                        return f;
                    }
                    fallbackPick ??= f;
                }
                if (fallbackPick != null)
                {
                    _log.LogInfo($"[ui] 字体来源: 任意字体资产 → {fallbackPick.name}");
                    return fallbackPick;
                }
            }
        }
        catch (Exception e) { _log.LogWarning($"[ui] 字体资产扫描失败: {e.Message}"); }

        // 4) ChangeFontByLanguage.fontZH
        try
        {
            var t = asm?.GetType("ChangeFontByLanguage", false);
            if (t != null)
            {
                var comps = Resources.FindObjectsOfTypeAll(t);
                _log.LogInfo($"[ui] ChangeFontByLanguage 实例数 {comps?.Length ?? 0}");
                foreach (var comp in comps)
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

        // 5) TMP 默认
        try
        {
            var def = TMP_Settings.defaultFontAsset;
            if (def != null)
            {
                _log.LogInfo($"[ui] 字体来源: TMP 默认 → {def.name}");
                return def;
            }
            _log.LogInfo("[ui] TMP_Settings.defaultFontAsset 为空");
        }
        catch (Exception e) { _log.LogWarning($"[ui] 读 TMP 默认失败: {e.Message}"); }

        _log.LogWarning("[ui] 五条路径都取不到字体");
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
            _title.text = _asciiFallback ? r.Zone : r.ZoneName;
            _body.text = BuildBody(r);
            _hint.text = _asciiFallback
                ? "F8 close   Q/E switch zone"
                : "F8 关闭　　Q/E 切换区域";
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
        sb.AppendLine(A($"当前区域　{r.ZoneName}　({r.Scene})",
                        $"ZONE  {r.Zone}  ({r.Scene})", "#8fdcd6"));
        sb.AppendLine();

        if (r.Zones.Count > 0)
        {
            var z = r.Zones[Mathf.Clamp(_zoneIndex, 0, r.Zones.Count - 1)];
            var left = z.Total - z.Owned;

            sb.AppendLine(A($"{z.Name}　{z.Owned}/{z.Total}　" +
                            (left > 0 ? $"还缺 {left}" : "已集齐"),
                            $"{z.Zone}  {z.Owned}/{z.Total}  " +
                            (left > 0 ? $"missing {left}" : "complete"), "#8fdcd6"));
            sb.AppendLine();

            if (z.Missing.Count > 0)
            {
                foreach (var m in z.Missing.Take(8))
                    sb.AppendLine(" · " + m);
                if (z.Missing.Count > 8)
                    sb.AppendLine($"  ... and {z.Missing.Count - 8} more");
            }
            else
            {
                sb.AppendLine(A("  这个区域已经全部收齐了", "  all collected"));
            }

            if (r.UnmappedItems > 0)
                sb.AppendLine(A($"  （另有 {r.UnmappedItems} 件缺位置数据）",
                                $"  (+{r.UnmappedItems} items without location)"));

            sb.AppendLine();
        }

        // 第二段：能力
        var ownedCount = r.Abilities.FindAll(a => a.Owned).Count;
        sb.AppendLine(A($"主线能力　{ownedCount}/{r.Abilities.Count}",
                        $"ABILITIES  {ownedCount}/{r.Abilities.Count}", "#8fdcd6"));
        sb.AppendLine();

        if (_route != null && _route.Count > 0)
        {
            sb.Append(_route.Render(7, _asciiFallback));
        }
        else
        {
            foreach (var a in r.Abilities)
            {
                var mark = a.Owned ? "[x]" : "[ ]";
                sb.AppendLine($"  {mark} {( _asciiFallback ? a.Field : a.Label)}");
            }
        }

        return sb.ToString();
    }

    /// <summary>按是否降级选中文或英文文案。</summary>
    private string A(string chinese, string ascii, string? color = null)
    {
        var s = _asciiFallback ? ascii : chinese;
        return color == null ? s : $"<color={color}>{s}</color>";
    }
}
