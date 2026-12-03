using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.UI;

namespace SilkLedger;

/// <summary>
/// 在 QuickMap 上标出追踪目标的位置。
///
/// 原理：
///   1. 地图上每个房间是一个 GameMapScene 组件，它自己有 transform（贴图位置）。
///   2. 目标在场景内的局部坐标（pins.json 的 x/y）相对场景原点。
///   3. 所以「地图上的点」= GameMapScene.transform.position
///                        + 局部坐标 × 场景贴图缩放
///
/// 为什么不直接调 GameMap.GetMapPosition：那个方法要传 5 个参数
/// （Vector2, GameMapScene, GameObject, Vector2, Vector2），其中两个是
/// 输出用的 bounds，语义要靠猜。手工算更直白，也能自己验证。
///
/// 只画一个小方块 + 目标名，不干扰游戏原有地图元素。
/// </summary>
public sealed class QuickMapMarker
{
    private readonly ManualLogSource _log;

    private GameObject? _root;
    private RectTransform? _dot;
    private Text? _label;
    private Font? _font;
    private Camera? _uiCamera;

    private bool _built;
    private string _lastLabel = "";

    // 地图贴图的实际尺寸与场景尺寸之比，由 data/map_transform.json 提供
    // （tools/extract_map_transform.py 从 maps_assets_all.bundle 算出）。
    // 读不到数据时退回 1，此时标点位置会有偏移。
    private float _sceneToMapScale = 1f;
    private Dictionary<string, (float X, float Y)> _sceneScale =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 载入每个场景的地图缩放系数。没有这份数据也能跑，只是标点不准。
    /// </summary>
    public void LoadTransform(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                _log.LogWarning($"[mark] 找不到 {path}，标点位置会不准");
                return;
            }

            var text = File.ReadAllText(path);
            var rows = MiniJson.ParseArrayOfObjects(text);
            // 兼容两种格式：数组 [{scene,scaleX,scaleY}] 或对象
            foreach (var r in rows)
            {
                var s = MiniJson.Str(r, "scene");
                if (string.IsNullOrEmpty(s)) continue;
                _sceneScale[s] = (MiniJson.Num(r, "scaleX"), MiniJson.Num(r, "scaleY"));
            }
            _log.LogInfo($"[mark] 载入 {_sceneScale.Count} 个场景的地图缩放");
        }
        catch (Exception e)
        {
            _log.LogWarning($"[mark] 读缩放表失败: {e.Message}");
        }
    }

    /// <summary>取该场景的缩放系数；没有就用全局值。</summary>
    private float ScaleFor(string scene)
    {
        if (!string.IsNullOrEmpty(scene) && _sceneScale.TryGetValue(scene, out var v) && v.X > 0f)
            return v.X;
        return _sceneToMapScale;
    }

    public QuickMapMarker(ManualLogSource log) => _log = log;

    public void Dispose()
    {
        try
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
            _built = false;
        }
        catch { }
    }

    /// <summary>
    /// 更新标记位置。传 null 表示隐藏。
    /// mapScene：目标房间的 GameMapScene（已由调用方按场景名找到）。
    /// localPos：目标在该场景内的局部坐标。
    /// </summary>
    public void Show(object? mapScene, Vector2 localPos, string label)
    {
        try
        {
            if (mapScene == null)
            {
                Note("mapScene=null");
                Hide();
                return;
            }

            var comp = mapScene as Component;
            if (comp == null) { Note("not a Component"); Hide(); return; }

            // 房间在地图上没解锁时不显示（避免剧透未探索区域）
            if (!IsMapped(mapScene)) { Note("IsMapped=false"); Hide(); return; }

            if (!_built) Build();
            if (_root == null || _dot == null) { Note("UI 没建起来"); return; }

            var sceneName = SceneNameOf(mapScene);
            var sceneScale = ScaleFor(sceneName);

            // 世界坐标 → 屏幕坐标
            var world = comp.transform.position +
                        new Vector3(localPos.x * sceneScale, localPos.y * sceneScale, 0f);

            var cam = GetCamera();
            if (cam == null) { Note("没有相机"); Hide(); return; }

            var screen = cam.WorldToScreenPoint(world);
            if (screen.z < 0f) { Note("点在相机后面"); Hide(); return; }

            // Canvas 是 ScreenSpaceOverlay，所以屏幕坐标直接就是 anchoredPosition
            // （锚点设在左下角，pivot 也设左下角）
            var canvas = _root.GetComponent<Canvas>();
            var uiScale = canvas != null && canvas.scaleFactor > 0 ? canvas.scaleFactor : 1f;
            _dot.anchoredPosition = new Vector2(screen.x / uiScale, screen.y / uiScale);

            if (_label != null && _lastLabel != label)
            {
                _lastLabel = label;
                _label.text = label;
            }

            if (!_root.activeSelf) _root.SetActive(true);

            // 位置变化时打一次，方便判断标点落在哪
            var posSig = $"{label}@{screen.x:0},{screen.y:0} world={world.x:0.#},{world.y:0.#}";
            Note(posSig);
        }
        catch (Exception e)
        {
            _log.LogWarning($"[mark] 更新标记失败: {e.Message}");
            Hide();
        }
    }

    private string _lastNote = "";
    private void Note(string s)
    {
        if (s == _lastNote) return;
        _lastNote = s;
        _log.LogInfo($"[mark] {s}");
    }

    public void Hide()
    {
        if (_root != null && _root.activeSelf) _root.SetActive(false);
    }

    /// <summary>房间是否已在地图上解锁。</summary>
    private bool IsMapped(object mapScene)
    {
        try
        {
            var pi = mapScene.GetType().GetProperty("IsMapped",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (pi?.GetValue(mapScene) is bool b) return b;
            return true;   // 读不到就按可见处理，别把功能整个关掉
        }
        catch { return true; }
    }

    /// <summary>取 GameMapScene 的场景名（get_Name）。</summary>
    private string SceneNameOf(object mapScene)
    {
        try
        {
            var pi = mapScene.GetType().GetProperty("Name",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return pi?.GetValue(mapScene) as string ?? "";
        }
        catch { return ""; }
    }

    /// <summary>
    /// 按场景名找地图上的房间对象（GameMapScene）。
    /// 地图上有几百个房间贴图，每次全扫太贵，所以缓存「场景名 → 组件」。
    /// </summary>
    private Dictionary<string, object>? _sceneIndex;
    private float _indexBuiltAt = -1f;

    public object? FindMapScene(string sceneName)
    {
        try
        {
            if (string.IsNullOrEmpty(sceneName)) return null;

            // 地图在换区域时会重建，索引 30 秒过期一次，够用又不至于卡
            var now = Time.unscaledTime;
            if (_sceneIndex == null || now - _indexBuiltAt > 30f)
            {
                _sceneIndex = BuildIndex();
                _indexBuiltAt = now;
                if (_sceneIndex != null)
                    _log.LogInfo($"[mark] 地图房间索引 {_sceneIndex.Count} 个");
            }

            return _sceneIndex != null && _sceneIndex.TryGetValue(sceneName, out var v) ? v : null;
        }
        catch { return null; }
    }

    private Dictionary<string, object>? BuildIndex()
    {
        try
        {
            var t = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("GameMapScene", false))
                .FirstOrDefault(x => x != null);
            if (t == null) return null;

            var dict = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            var all = Resources.FindObjectsOfTypeAll(t);
            var nameProp = t.GetProperty("Name",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

            foreach (var o in all)
            {
                if (o is not Component c) continue;
                try
                {
                    var n = nameProp?.GetValue(o) as string;
                    if (!string.IsNullOrEmpty(n) && !dict.ContainsKey(n!))
                        dict[n!] = o;
                }
                catch { }
            }
            return dict;
        }
        catch (Exception e)
        {
            _log.LogWarning($"[mark] 建索引失败: {e.Message}");
            return null;
        }
    }

    private Camera? GetCamera()
    {
        try
        {
            if (_uiCamera != null) return _uiCamera;
            // ScreenSpaceOverlay 用 null 相机也行，但 WorldToScreenPoint 需要一个相机。
            // 用主相机；地图本身也是主相机渲染的。
            _uiCamera = Camera.main;
            return _uiCamera;
        }
        catch { return null; }
    }

    private void Build()
    {
        try
        {
            _font = FindFont();

            _root = new GameObject("SilkLedgerMapMarker");
            UnityEngine.Object.DontDestroyOnLoad(_root);

            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 32002;   // 压在浮条之上

            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;

            // 点
            var dotGo = new GameObject("Dot");
            dotGo.transform.SetParent(_root.transform, false);
            _dot = dotGo.AddComponent<RectTransform>();
            _dot.anchorMin = Vector2.zero;
            _dot.anchorMax = Vector2.zero;
            _dot.pivot = new Vector2(0.5f, 0.5f);
            _dot.sizeDelta = new Vector2(18f, 18f);

            var img = dotGo.AddComponent<Image>();
            img.color = new Color(0.45f, 0.95f, 0.75f, 0.95f);
            img.raycastTarget = false;

            // 外圈描边，亮一点
            var outline = dotGo.AddComponent<Outline>();
            outline.effectColor = new Color(0.10f, 0.30f, 0.25f, 0.9f);
            outline.effectDistance = new Vector2(2f, -2f);

            // 文字
            if (_font != null)
            {
                var textGo = new GameObject("Label");
                textGo.transform.SetParent(dotGo.transform, false);
                var trt = textGo.AddComponent<RectTransform>();
                trt.anchorMin = new Vector2(0.5f, 1f);
                trt.anchorMax = new Vector2(0.5f, 1f);
                trt.pivot = new Vector2(0.5f, 0f);
                trt.anchoredPosition = new Vector2(0f, 14f);
                trt.sizeDelta = new Vector2(300f, 26f);

                _label = textGo.AddComponent<Text>();
                _label.font = _font;
                _label.fontSize = 18;
                _label.color = new Color(0.88f, 1f, 0.94f, 1f);
                _label.alignment = TextAnchor.LowerCenter;
                _label.raycastTarget = false;
                _label.supportRichText = true;
                _label.horizontalOverflow = HorizontalWrapMode.Overflow;
                _label.verticalOverflow = VerticalWrapMode.Overflow;
                _label.text = _lastLabel;
            }

            _root.SetActive(false);
            _built = true;
            _log.LogInfo("[mark] 地图标记已构建");
        }
        catch (Exception e)
        {
            _log.LogError($"[mark] 构建失败: {e}");
            _root = null;
            _built = false;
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
                var f = Font.CreateDynamicFontFromOSFont(hit, 18);
                if (f != null) return f;
            }
        }
        catch { }
        return null;
    }
}
