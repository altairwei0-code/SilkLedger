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

    /// <summary>
    /// 每个场景在地图上的变换。pos 是「场景原点（左下角）在地图上的坐标」，
    /// scale 是「场景单位 → 地图单位」的系数。
    /// 于是：地图坐标 = pos + 场景局部坐标 * scale。
    ///
    /// 数据由 tools/extract_map_transform.py 从 maps_assets_all.bundle 算出，
    /// 系数 0.016428（≈ 1/60.87），是靠 610 对门的几何关系拟合出来的，
    /// 不是估的。读不到数据时退回 1，标点会偏但功能不崩。
    /// </summary>
    internal sealed class SceneXform
    {
        public float Px, Py;      // 场景原点在地图上的位置
        public float Sx, Sy;      // 缩放
    }

    private readonly Dictionary<string, SceneXform> _sceneXform =
        new(StringComparer.OrdinalIgnoreCase);

    private float _globalScale = 1f;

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

            // 格式是对象：{"_globalScale":[...], "Bone_12":{"pos":[x,y],"scale":[sx,sy],...}, ...}
            // MiniJson 只会解析「对象数组」，所以这里自己走一遍。
            var text = File.ReadAllText(path);
            if (!MapTransformParser.TryParse(text, _sceneXform, out var global))
            {
                _log.LogWarning("[mark] map_transform.json 解析失败");
                return;
            }
            if (global > 0f) _globalScale = global;

            _log.LogInfo($"[mark] 载入 {_sceneXform.Count} 个场景的地图变换，全局缩放 {_globalScale}");
        }
        catch (Exception e)
        {
            _log.LogWarning($"[mark] 读缩放表失败: {e.Message}");
        }
    }

    /// <summary>取该场景的地图变换；没有就返回 null（调用方会退回旧算法）。</summary>
    private SceneXform? XformFor(string scene) =>
        !string.IsNullOrEmpty(scene) && _sceneXform.TryGetValue(scene, out var v) ? v : null;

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
            var xf = XformFor(sceneName);

            Vector3 world;
            if (xf != null)
            {
                // 有精确变换：直接用数据算，不依赖场景里那个贴图锚点。
                // pos 已经把「原点在房间左下角」这个偏移折进去了。
                world = new Vector3(xf.Px + localPos.x * xf.Sx,
                                    xf.Py + localPos.y * xf.Sy, 0f);
            }
            else
            {
                // 没数据：退回贴图锚点 + 全局缩放的粗算法，位置会偏
                world = comp.transform.position +
                        new Vector3(localPos.x, localPos.y, 0f) * _globalScale;
                Note($"no transform for {sceneName}, using fallback");
            }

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

            // 打点日志：world 是固定算出来的，screen 会随地图拖动变化。
            // 必须按「目标变化」而不是「位置变化」触发，否则拖地图会刷屏。
            var posSig = $"{label} world=({world.x:0.##},{world.y:0.##})";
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
            _isMappedProp ??= mapScene.GetType().GetProperty("IsMapped",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (_isMappedProp?.GetValue(mapScene) is bool b) return b;
            return true;   // 读不到就按可见处理，别把功能整个关掉
        }
        catch { return true; }
    }

    private PropertyInfo? _isMappedProp;
    private PropertyInfo? _nameProp;

    /// <summary>取 GameMapScene 的场景名（get_Name）。</summary>
    private string SceneNameOf(object mapScene)
    {
        try
        {
            _nameProp ??= mapScene.GetType().GetProperty("Name",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            return _nameProp?.GetValue(mapScene) as string ?? "";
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

            // 建索引要扫 800 多个对象，不能定期重建（会卡顿）。
            // 策略：只在「还没建」或「查不到」时才重建，且限流 3 秒，
            // 避免一直查不到的场景每帧重扫。
            var now = Time.unscaledTime;
            if (_sceneIndex == null)
            {
                _sceneIndex = BuildIndex();
                _indexBuiltAt = now;
                if (_sceneIndex != null)
                    _log.LogInfo($"[mark] 地图房间索引 {_sceneIndex.Count} 个");
            }

            if (_sceneIndex != null && _sceneIndex.TryGetValue(sceneName, out var v) && v != null)
                return v;

            // 查不到：可能是地图刚换区域重建过，重建一次再试（限流）
            if (now - _indexBuiltAt > 3f)
            {
                _indexBuiltAt = now;
                _sceneIndex = BuildIndex();
                if (_sceneIndex != null && _sceneIndex.TryGetValue(sceneName, out var v2))
                    return v2;
            }
            return null;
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
