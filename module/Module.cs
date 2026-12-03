using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using SilkLedger.Contract;
using UnityEngine;

namespace SilkLedger.Module;

/// <summary>
/// 可热重载的业务模块。宿主负责生命周期，这里只做实际工作。
///
/// 与旧版的区别：不再是 BaseUnityPlugin，由宿主驱动 Start/Update/Stop。
/// 配置项仍走 BepInEx 的 ConfigFile，但需要自己创建。
/// </summary>
public sealed class SilkLedgerModule : IModule
{
    public string Version => "0.3.0-hotreload";

    private IModuleHost _host = null!;
    private ConfigFile _config = null!;

    private GameSnapshot _snapshot = null!;
    private PinIndex? _pins;
    private SceneGraph? _graph;
    private Route? _route;
    private LedgerOverlay _overlay = null!;
    private MapStateProbe? _mapProbe;
    private QuickMapWatcher? _quickMap;
    private TrackBar? _trackBar;
    private QuickMapMarker? _mapMarker;
    private DiagLocalization? _diag;

    private ConfigEntry<KeyCode> _dumpKey = null!;
    private ConfigEntry<KeyCode> _overlayKey = null!;
    private ConfigEntry<bool> _autoDump = null!;
    private ConfigEntry<float> _autoDumpInterval = null!;

    private string _lastScene = "";
    private float _nextAuto;
    private bool _updateErrorLogged;
    private float _nextLearnCheck;
    /// <summary>下次检查换场景的时间。以前漏了这个，导致每帧都做反射扫描。</summary>
    private float _nextSceneCheck;
    private const float SceneCheckInterval = 0.5f;
    private float _nextTrackCheck;
    private string _lastTrackSig = "";
    private string _lastMarkSig = "";
    private string _savedAbilityField = "";
    private string _lastTrackedId = "";
    /// <summary>是否已经拍过能力基线（进存档后的第一帧）。</summary>
    private bool _abilityBaselineDone;
    /// <summary>上一次看到的能力状态，用来发现「刚刚拿到」的那一刻。</summary>
    private Dictionary<string, bool> _lastAbilities = new();

    private string DumpPath =>
        Path.Combine(_host.ConfigDirectory, "SilkLedger", "snapshot.json");

    /// <summary>
    /// 运行时学到的「某能力在哪个场景首次变 true」。
    /// 祠坛那三个能力（丝矛 / 丝球 / 丝刃冲刺）共用一套 9 分支模板，
    /// 静态数据读不出具体是哪一处，只能靠这里补。
    /// </summary>
    private string LearnedPath =>
        Path.Combine(_host.ConfigDirectory, "SilkLedger", "learned_abilities.json");

    /// <summary>当前追踪目标（物品 id 或 ability:字段名）。重载后恢复用。</summary>
    private string TrackPath =>
        Path.Combine(_host.ConfigDirectory, "SilkLedger", "tracked.txt");

    public void Start(IModuleHost host)
    {
        _host = host;

        _config = new ConfigFile(
            Path.Combine(host.ConfigDirectory, "io.github.weihua.silkledger.cfg"), true);

        var dataDir = Path.Combine(host.PluginRoot, "data");
        _pins = PinIndex.Load(Path.Combine(dataDir, "pins.json"), MakeLogSource(host));
        _graph = SceneGraph.Load(Path.Combine(dataDir, "scene_graph.json"), MakeLogSource(host));
        _route = Route.Load(Path.Combine(dataDir, "route.json"), MakeLogSource(host));

        _snapshot = new GameSnapshot(MakeLogSource(host), _pins, _route);
        _overlay = new LedgerOverlay(MakeLogSource(host));
        _mapProbe = new MapStateProbe(MakeLogSource(host));
        _quickMap = new QuickMapWatcher(MakeLogSource(host));
        _quickMap.Install();
        _trackBar = new TrackBar(MakeLogSource(host));
        _mapMarker = new QuickMapMarker(MakeLogSource(host));
        _mapMarker.LoadTransform(Path.Combine(dataDir, "map_transform.json"));
        _diag = new DiagLocalization(MakeLogSource(host));
        _overlay.SetRoute(_route);

        _dumpKey = _config.Bind("General", "Dump Key", KeyCode.F9,
            "手动导出当前进度到 snapshot.json");
        _overlayKey = _config.Bind("General", "Overlay Key", KeyCode.F8,
            "呼出/关闭进度面板");
        _autoDump = _config.Bind("General", "Auto Dump", true,
            "换场景时自动导出。只写自己的 JSON，不碰存档。");
        _autoDumpInterval = _config.Bind("General", "Auto Dump Interval", 3f,
            "自动导出的最小间隔（秒）。");

        // 恢复上次追踪的目标。热重载会新建实例，不恢复的话
        // 每次按 F12 都得重新选一遍。
        try
        {
            if (File.Exists(TrackPath))
            {
                var saved = File.ReadAllText(TrackPath).Trim();
                if (!string.IsNullOrEmpty(saved))
                {
                    _lastTrackedId = saved.StartsWith("ability:") ? "" : saved;
                    _savedAbilityField = saved.StartsWith("ability:") ? saved.Substring(8) : "";
                    host.Log($"[track] 恢复上次目标: {saved}");
                }
            }
        }
        catch { }

        host.Log($"[module] v{Version} 已启动，导出到 {DumpPath}");
    }

    public void Stop()
    {
        try { _overlay?.Dispose(); } catch { }
        try { _trackBar?.Dispose(); } catch { }
        try { _mapMarker?.Dispose(); } catch { }
        try { _quickMap?.Uninstall(); } catch { }
        _host.Log("[module] 已停止");
    }

    public void Update()
    {
        try
        {
            if (Input.GetKeyDown(_dumpKey.Value)) Dump("手动");

            if (Input.GetKeyDown(_overlayKey.Value))
            {
                if (!_overlay.IsShown) TryUpdateOverlay();
                _overlay.Toggle();
            }

            // 能力可能在原地拿到（不过场景），所以要定期对比；
            // 但绝不能每帧跑完整快照——那会把帧率拖垮。LearnAbilities 自己限流。
            LearnAbilities();

            // 追踪指引：只有开着地图才算、才显示。别的时候一律隐藏，
            // 免得破坏沉浸感（主人明确要求）。
            UpdateTracking();

            if (_overlay.IsShown)
            {
                // 全部用方向键 + Enter，不占用 WASD/JKL 这些玩家常用键。
                if (Input.GetKeyDown(KeyCode.LeftArrow)) { _overlay.CycleZone(-1); _host.Log("[key] ←"); }
                if (Input.GetKeyDown(KeyCode.RightArrow)) { _overlay.CycleZone(1); _host.Log("[key] →"); }
                if (Input.GetKeyDown(KeyCode.UpArrow)) { _overlay.MoveCursor(-1); _host.Log("[key] ↑"); }
                if (Input.GetKeyDown(KeyCode.DownArrow)) { _overlay.MoveCursor(1); _host.Log("[key] ↓"); }
                // Enter 不再需要：光标停在哪就追哪（MoveCursor 里已同步）。
                // 之前留着是因为可以「取消追踪」，但 ConfirmTrack 只处理区域物品，
                // 光标在能力上时直接 return，按键等于失效，反而误导。
            }

            if (Input.GetKeyDown(KeyCode.F10)) _diag?.Run();

            // 注意：_nextAuto 只在换场景时推进，所以这里必须自己限流。
            // 以前是每帧都往下走 → 每帧跑 SceneOf()（遍历 AppDomain 所有程序集），
            // 那是半秒一次卡顿的主要原因。
            if (!_autoDump.Value || Time.unscaledTime < _nextSceneCheck) return;
            _nextSceneCheck = Time.unscaledTime + SceneCheckInterval;

            var scene = _snapshot.IsSaveLoaded ? _snapshot.CurrentScene : "";
            if (string.IsNullOrEmpty(scene) || scene == _lastScene) return;

            _lastScene = scene;
            _nextAuto = Time.unscaledTime + _autoDumpInterval.Value;
            Dump("换场景");
        }
        catch (Exception e)
        {
            if (!_updateErrorLogged)
            {
                _updateErrorLogged = true;
                _host.Error($"[module] Update 出错（已抑制重复）: {e}");
            }
        }
    }

    /// <summary>
    /// 对比能力状态，新变 true 的记下当前场景/区域。
    /// 只追加不覆盖，已经学到的不会被后来的场景改掉。
    ///
    /// 性能：只读 14 个布尔值（ReadAbilityFlags），不建目录、不取图标。
    /// 一秒钟最多跑 4 次，单次开销是「14 次反射读字段」量级，可以忽略。
    /// </summary>
    /// <summary>
    /// 更新追踪指引。
    ///
    /// 规则（主人要求）：
    ///   - 只有正在看地图时才显示
    ///   - 没选中物品时不显示
    ///   - 同场景给方向和距离；不同场景只说「在哪个区域」
    ///
    /// 性能：限流 0.2 秒。位置读取和 pins 查找都不该每帧做。
    /// </summary>
    /// <summary>
    /// 能力追踪。能力没有坐标，只有区域 / 场景，所以分三档说：
    ///   同场景 → 直接说「就在这个房间」
    ///   同区域 → 说「同区域，换房间找」+ 同区域内的下一跳
    ///   跨区域 → 只说区域名
    /// </summary>
    private string DescribeAbility(Route.Step a)
    {
        var scene = _snapshot.CurrentScene;
        var currentZone = _snapshot.ZoneOfScene(scene);
        var targetZone = a.Zone;
        var zoneName = ZoneNames.Of(targetZone);

        // route.json 里补了精确场景的，能用场景比对
        if (!string.IsNullOrEmpty(a.Scene))
        {
            if (string.Equals(a.Scene, scene, StringComparison.OrdinalIgnoreCase))
                return $"<color=#8fe0c8>追踪</color>  {a.Name}  ·  就在这个房间";

            var hop = Tracker.NextHop(_graph, scene, a.Scene);
            var hopZone = string.IsNullOrEmpty(hop) ? "" : _snapshot.ZoneOfScene(hop!);
            var hopUsable = !string.IsNullOrEmpty(hop)
                            && string.Equals(hopZone, currentZone, StringComparison.OrdinalIgnoreCase);

            if (string.Equals(targetZone, currentZone, StringComparison.OrdinalIgnoreCase))
                return hopUsable
                    ? $"<color=#8fe0c8>追踪</color>  {a.Name}  ·  同区域，先往 {hop}"
                    : $"<color=#8fe0c8>追踪</color>  {a.Name}  ·  同区域，换房间找";

            return $"<color=#8fe0c8>追踪</color>  {a.Name}  ·  在{zoneName}";
        }

        // 只知道区域
        if (string.Equals(targetZone, currentZone, StringComparison.OrdinalIgnoreCase))
            return $"<color=#8fe0c8>追踪</color>  {a.Name}  ·  就在这个区域";

        return $"<color=#8fe0c8>追踪</color>  {a.Name}  ·  在{zoneName}";
    }

    /// <summary>记住追踪目标。只在内容变化时写盘，避免每 0.2 秒刷一次磁盘。</summary>
    private void SaveTracked(string key)
    {
        try
        {
            if (key == _savedTrackKey) return;
            _savedTrackKey = key;

            // 同步内存状态，这样面板关掉后还能继续追
            if (key.StartsWith("ability:"))
            {
                _savedAbilityField = key.Substring(8);
            }
            else
            {
                _savedAbilityField = "";
                _lastTrackedId = key;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(TrackPath)!);
            File.WriteAllText(TrackPath, key);
        }
        catch { }
    }

    private string _savedTrackKey = "";

    private void UpdateTracking()
    {
        try
        {
            if (_mapProbe == null) return;

            var now = Time.unscaledTime;
            if (now < _nextTrackCheck) return;
            _nextTrackCheck = now + 0.2f;

            // QuickMap 的开关由 Harmony hook 维护，比反射猜字段可靠。
            // patch 若挂不上（被别的 mod 抢先 / 方法改名），退回旧的反射探测，
            // 至少不至于完全不显示 —— 只是可能在大地图上也冒出来。
            var mapOpen = _quickMap?.IsInstalled == true
                ? QuickMapWatcher.IsOpen
                : (_mapProbe?.IsMapOpen() ?? false);

            // 能力页有选中的能力时，优先追踪能力（它没有坐标，走另一条路径）
            // 面板开着：以面板选择为准。
            // 面板关着：用重载前保存的目标（能力或物品二选一）。
            var ability = _overlay.IsShown
                ? _overlay.TrackedAbility
                : (!string.IsNullOrEmpty(_savedAbilityField)
                    ? _route?.Steps.FirstOrDefault(s => s.Field == _savedAbilityField && !s.Owned)
                    : null);

            if (ability != null)
            {
                SaveTracked("ability:" + ability.Field);
                if (mapOpen)
                {
                    _trackBar?.SetContent(DescribeAbility(ability));
                    // 有精确场景就在地图上标点（能力本身没有坐标，标在房间中心）
                    if (!string.IsNullOrEmpty(ability.Scene))
                        _mapMarker?.Show(_mapMarker.FindMapScene(ability.Scene),
                                         Vector2.zero, ability.Name);
                    else
                        _mapMarker?.Hide();
                }
                else
                {
                    _trackBar?.Hide();
                    _mapMarker?.Hide();
                }
                return;
            }

            // 只追踪「按 Enter 确认过」的那一条，光标移动不改变追踪目标
            // 面板开着：用面板光标所在条目。
            // 面板关着：用保存的目标（_lastTrackedId 由 SaveTracked 维护，
            // 并在 Start 里从磁盘恢复，所以热重载也不会丢）。
            string? id;
            if (_overlay.IsShown)
            {
                id = _overlay.TrackedItemId;
                if (!string.IsNullOrEmpty(id)) _lastTrackedId = id;
            }
            else
            {
                id = _lastTrackedId;
            }

            if (!string.IsNullOrEmpty(id)) SaveTracked(id!);

            // 诊断：状态变化时打一行，定位「为什么不显示」
            var sig = $"open={mapOpen} id={id ?? "(none)"} pins={(_pins != null)}";
            if (sig != _lastTrackSig)
            {
                _lastTrackSig = sig;
                _host.Log($"[track] {sig}");
            }

            if (!mapOpen || string.IsNullOrEmpty(id) || _pins == null)
            {
                _trackBar?.Hide();
                _mapMarker?.Hide();
                return;
            }

            var pin = _pins.Get(id!);
            if (pin == null)
            {
                _trackBar?.Hide();
                _mapMarker?.Hide();
                return;
            }

            var player = _snapshot.PlayerPosition();
            var scene = _snapshot.CurrentScene;
            var zoneName = ZoneNames.Of(pin.Zone);
            var currentZone = _snapshot.ZoneOfScene(scene);

            var result = Tracker.Compute(pin, player, scene, currentZone, zoneName);

            // 浮条内容：目标名 + 方位距离
            var detail = Tracker.Describe(result, zoneName);

            // 不在同一房间时，补充「下一跳往哪走」
            if (!result.SameScene)
            {
                var hop = Tracker.NextHop(_graph, scene, pin.Scene);
                // 只信「同区域内的下一跳」。跨区域的路线图缺电梯/铃铛这类
                // 交通方式（它们不走 transition_points），路线可能是错的，
                // 与其指错方向，不如只说区域名。
                var hopZone = string.IsNullOrEmpty(hop) ? "" : _snapshot.ZoneOfScene(hop!);
                var hopUsable = !string.IsNullOrEmpty(hop)
                                && !string.IsNullOrEmpty(hopZone)
                                && string.Equals(hopZone, currentZone, StringComparison.OrdinalIgnoreCase);

                if (hopUsable)
                    detail += $"  ·  先往 {hop}";
            }

            var text = $"<color=#8fe0c8>追踪</color>  {pin.Id}  ·  {detail}";
            _trackBar?.SetContent(text);

            // 地图上标出目标位置（用物品在场景内的真实局部坐标）
            var mapScene = _mapMarker?.FindMapScene(pin.Scene);
            if (mapScene != null)
                _mapMarker!.Show(mapScene, new Vector2(pin.X, pin.Y), pin.Id);
            else
            {
                var msig = $"scene={pin.Scene} found=false";
                if (msig != _lastMarkSig)
                {
                    _lastMarkSig = msig;
                    _host.Log($"[mark] {msig}");
                }
                _mapMarker?.Hide();
            }
        }
        catch (Exception e)
        {
            _host.Warn($"[track] 更新追踪失败: {e.Message}");
        }
    }

    private void LearnAbilities()
    {
        try
        {
            var now = Time.unscaledTime;
            if (now < _nextLearnCheck) return;
            _nextLearnCheck = now + 0.5f;

            var flags = _snapshot.ReadAbilityFlags();
            if (flags == null) return;

            var scene = _snapshot.CurrentScene;
            if (string.IsNullOrEmpty(scene)) return;

            // 第一次观察只记录基线，不判定「刚解锁」。
            // 否则进存档那一刻，已经拥有的能力会全部被当成刚拿到，
            // 记到开场场景下，数据全错。
            // 首次观察只建基线，不判定「刚解锁」。
            //
            // 坑：基线只在进程内，F12 热重载会新建实例、基线丢失，
            // 于是重载那一刻已经拥有的能力全被判成「刚拿到」，记到当前场景
            // （实测把丝线投掷/羽笔/疾冲全记成了「深坞」）。
            //
            // 所以：首次观察时，凡是已经拥有的能力都视为「本来就有」，
            // 一律记进基线，绝不 write。要记录真实解锁点，只能从
            // 「本次会话中观察到 false → true」来，那种情况必然发生在
            // 基线建立之后。
            if (!_abilityBaselineDone)
            {
                foreach (var (field, _, owned) in flags) _lastAbilities[field] = owned;
                _abilityBaselineDone = true;
                _host.Log($"[learn] 基线已建立（已拥有 {flags.Count(f => f.Owned)}/{flags.Count}），不记录");
                return;
            }

            var learned = LoadLearned();
            var changed = false;
            var zone = "";   // 只有真要写盘时才去查区域（那步比读 bool 贵）

            foreach (var (field, label, owned) in flags)
            {
                var wasOwned = _lastAbilities.TryGetValue(field, out var prev) && prev;
                _lastAbilities[field] = owned;

                if (!owned || wasOwned) continue;
                if (learned.Any(x => x.Field == field)) continue;

                if (zone.Length == 0) zone = _snapshot.ZoneOfScene(scene);

                learned.Add(new LearnedAbility
                {
                    Field = field,
                    Label = label,
                    Scene = scene,
                    Zone = zone,
                    ZoneName = "",
                });
                changed = true;
                _host.Log($"[learn] {label} 首次出现在 {scene} ({zone})");
            }

            if (!changed) return;
            Directory.CreateDirectory(Path.GetDirectoryName(LearnedPath)!);
            File.WriteAllText(LearnedPath, ToJson(learned));
        }
        catch (Exception e)
        {
            _host.Warn($"[learn] 记录能力来源失败: {e.Message}");
        }
    }

    private sealed class LearnedAbility
    {
        public string Field = "";
        public string Label = "";
        public string Scene = "";
        public string Zone = "";
        public string ZoneName = "";
    }

    /// <summary>写成对象数组，读的时候直接复用 MiniJson 的数组解析。</summary>
    private static string ToJson(List<LearnedAbility> rows)
    {
        var w = new JsonWriter();
        w.BeginArray();
        foreach (var a in rows)
        {
            w.BeginObject();
            w.Prop("field", a.Field).Prop("label", a.Label)
             .Prop("scene", a.Scene).Prop("zone", a.Zone).Prop("zoneName", a.ZoneName);
            w.EndObject();
        }
        w.EndArray();
        return w.ToString();
    }

    private List<LearnedAbility> LoadLearned()
    {
        try
        {
            if (!File.Exists(LearnedPath)) return new();
            return MiniJson.ParseArrayOfObjects(File.ReadAllText(LearnedPath))
                .Select(o => new LearnedAbility
                {
                    Field = MiniJson.Str(o, "field"),
                    Label = MiniJson.Str(o, "label"),
                    Scene = MiniJson.Str(o, "scene"),
                    Zone = MiniJson.Str(o, "zone"),
                    ZoneName = MiniJson.Str(o, "zoneName"),
                })
                .Where(a => !string.IsNullOrEmpty(a.Field))
                .ToList();
        }
        catch { return new(); }
    }

    private void TryUpdateOverlay()
    {
        try
        {
            if (!_snapshot.IsSaveLoaded) return;
            var r = _snapshot.Build();
            if (r != null) _overlay.SetReport(r);
        }
        catch (Exception e) { _host.Error($"[module] 刷新面板失败: {e}"); }
    }

    private void Dump(string reason)
    {
        try
        {
            if (!_snapshot.IsSaveLoaded)
            {
                _host.Log($"[{reason}] 还没进存档，跳过");
                return;
            }

            var r = _snapshot.Build();
            if (r == null) { _host.Warn($"[{reason}] 读不到 PlayerData"); return; }

            Directory.CreateDirectory(Path.GetDirectoryName(DumpPath)!);
            File.WriteAllText(DumpPath, _snapshot.ToJson(r));
            _overlay.SetReport(r);

            _host.Log($"[{reason}] {r.ZoneName} / {r.Scene} | 完成度 {r.CompletionPercent}% | " +
                      $"能力 {r.Abilities.FindAll(a => a.Owned).Count}/{r.Abilities.Count} | " +
                      $"工具 {r.Owned("Tool")}/{r.Total("Tool")} | " +
                      $"收藏 {r.Owned("Collectable")}/{r.Total("Collectable")} | " +
                      $"遗物 {r.Owned("Relic")}/{r.Total("Relic")} | " +
                      $"区域 {r.Zones.Count}");
        }
        catch (Exception e)
        {
            _host.Error($"[module] 导出失败: {e}");
        }
    }

    /// <summary>
    /// 现有代码用 BepInEx 的 ManualLogSource，这里做一个适配，
    /// 让它们继续按老接口工作，避免大改。
    ///
    /// 注意：整个模块只建一个实例并复用。以前每次调用都新建一个并加进
    /// Logger.Sources，而 Start 里有 10 处调用 —— 每按一次 F12 就泄漏
    /// 10 个监听器，日志会重复输出且内存缓慢增长。
    /// </summary>
    private static BepInEx.Logging.ManualLogSource MakeLogSource(IModuleHost host)
    {
        // 热重载会加载新程序集，静态字段会重新初始化，所以不能用 Lazy 缓存。
        // 正确做法：先去 Logger.Sources 找同名的，有就复用。
        // 否则每按一次 F12 就多注册 10 个监听器，日志重复、内存缓慢增长。
        try
        {
            foreach (var existing in BepInEx.Logging.Logger.Sources)
            {
                if (existing is BepInEx.Logging.ManualLogSource m
                    && m.SourceName == "SilkLedger")
                    return m;
            }
        }
        catch { }

        var src = new BepInEx.Logging.ManualLogSource("SilkLedger");
        BepInEx.Logging.Logger.Sources.Add(src);
        return src;
    }
}
