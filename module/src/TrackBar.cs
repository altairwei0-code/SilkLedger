using System;
using System.Linq;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace SilkLedger;

/// <summary>
/// 独立于面板的追踪浮条。
///
/// 为什么要独立：主人要求指引「和地图一起出现」，不要挤在 F8 面板里。
/// 所以这里自己建一个很小的 UI，只在 MapStateProbe 判定地图打开时显示，
/// 关掉地图立刻消失——和面板的开关状态完全无关。
///
/// 位置放在屏幕上方居中偏左，避开游戏地图本身的 UI 元素。
/// </summary>
public sealed class TrackBar
{
    private readonly ManualLogSource _log;

    private GameObject? _root;
    private Text? _text;
    private Image? _bg;
    private Font? _font;

    private string _content = "";
    private bool _visible;

    private static readonly Color BgColor = new(0.02f, 0.03f, 0.04f, 0.72f);
    private static readonly Color TextColor = new(0.85f, 0.95f, 0.91f, 1f);
    private static readonly Color BorderColor = new(0.30f, 0.55f, 0.50f, 0.55f);

    public TrackBar(ManualLogSource log) => _log = log;

    public void Dispose()
    {
        try
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
            _visible = false;
        }
        catch { }
    }

    /// <summary>更新内容。text 为空就隐藏。</summary>
    public void SetContent(string text)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                Hide();
                return;
            }

            if (_root == null) Build();
            if (_root == null) return;

            if (_content != text)
            {
                _content = text;
                if (_text != null) _text.text = text;
            }

            if (!_visible)
            {
                _root.SetActive(true);
                _visible = true;
            }
        }
        catch (Exception e) { _log.LogWarning($"[track] 更新浮条失败: {e.Message}"); }
    }

    public void Hide()
    {
        if (_root == null || !_visible) return;
        _root.SetActive(false);
        _visible = false;
        _content = "";
    }

    private void Build()
    {
        try
        {
            _font = FindFont();
            if (_font == null) { _log.LogError("[track] 取不到字体"); return; }

            _root = new GameObject("SilkLedgerTrackBar");
            UnityEngine.Object.DontDestroyOnLoad(_root);

            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32001;   // 比面板高一层

            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            var bgGo = new GameObject("Bg");
            bgGo.transform.SetParent(_root.transform, false);
            var rt = bgGo.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0.5f, 1f);
            rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, -120f);   // 屏幕上沿往下
            rt.sizeDelta = new Vector2(760f, 52f);

            _bg = bgGo.AddComponent<Image>();
            _bg.color = BgColor;
            _bg.raycastTarget = false;

            var outline = bgGo.AddComponent<Outline>();
            outline.effectColor = BorderColor;
            outline.effectDistance = new Vector2(1.5f, -1.5f);

            var textGo = new GameObject("Text");
            textGo.transform.SetParent(bgGo.transform, false);
            var trt = textGo.AddComponent<RectTransform>();
            trt.anchorMin = Vector2.zero;
            trt.anchorMax = Vector2.one;
            trt.offsetMin = new Vector2(18f, 0f);
            trt.offsetMax = new Vector2(-18f, 0f);

            _text = textGo.AddComponent<Text>();
            _text.font = _font;
            _text.fontSize = 24;
            _text.color = TextColor;
            _text.alignment = TextAnchor.MiddleCenter;
            _text.raycastTarget = false;
            _text.supportRichText = true;
            _text.horizontalOverflow = HorizontalWrapMode.Overflow;
            _text.verticalOverflow = VerticalWrapMode.Overflow;
            _text.text = _content;

            _root.SetActive(false);
            _visible = false;

            _log.LogInfo("[track] 浮条已构建");
        }
        catch (Exception e)
        {
            _log.LogError($"[track] 构建浮条失败: {e}");
            _root = null;
        }
    }

    private Font? FindFont()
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
                if (hit == null) continue;
                var f = Font.CreateDynamicFontFromOSFont(hit, 24);
                if (f != null) return f;
            }
        }
        catch { }

        foreach (var want in candidates)
        {
            try
            {
                var f = Font.CreateDynamicFontFromOSFont(want, 24);
                if (f != null) return f;
            }
            catch { }
        }
        return null;
    }
}
