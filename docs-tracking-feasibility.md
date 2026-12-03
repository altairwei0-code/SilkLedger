# 追踪功能可行性（已验证）

目标：面板里选中一件物品或一个能力，在地图上标出「我离它多远、往哪走」。

## 结论：可行

三条关键事实都已经用游戏数据验证过。

### 1. 位置数据是真实世界坐标

`pins.json` 里的 `x/y` 就是场景内的局部坐标，和游戏里 `Transform.m_LocalPosition` 同一参考系。

验证：Silk Snare 标的是 `Weave_14 (66.53, 6.716)`，
在 `weave_14.bundle` 里找最近的 Transform，结果是 `(66.52999877929688, 6.7162981033325195)`，
**误差 0.004**。所以数据不是估的，能直接用来算距离。

### 2. 玩家位置能拿到

`HeroController` 有 `transform` 字段（579 个字段里实打实存在）。
`GameMap` 上还有：

```
GetLocalScenePos()          // 玩家在当前场景的局部坐标
markerToGameMapLocal        // 场景坐标 → 地图坐标的换算
currentScenePos / currentSceneSize
GetMapPosition / UpdateMapPosition
```

### 3. 地图坐标系能换算

`GameMap.markerToGameMapLocal` 就是官方的「场景局部坐标 → 地图」变换。
`GameMapScene`（26 字段）承载每个场景在地图上的摆放。

## 实现路径

### 阶段一：同场景直接给方向和距离（成本低，立刻可用）

玩家和物品在同一个场景时，两个坐标可以直接相减，得到：

- 直线距离
- 方位（左/右/上/下，或八方向）
- 高度差

面板上加一行：「→ 向右 42m，略高」。这对「就在附近但找不到」的场景最有用。

**不需要**读地图坐标系，只用 `HeroController.transform` 和 pins 的 x/y。

### 阶段二：跨场景给路线（成本中等）

不同场景时算不了直线，只能给「你在 X 区，它在 Y 区，往哪个方向」。

可以用 `transition_points.json`（1597 条场景连接关系）做 BFS，
得出「从当前场景到目标场景，下一跳是哪个场景」。

### 阶段三：地图上画针（成本高，风险大）

需要 hook 游戏的地图 UI，往 `MapPin` / 标记系统里塞自己的针。
风险：会和 Completionist Map 这类 mod 打架，游戏更新也容易坏。

**建议先不做**，用面板文字 + 屏幕边缘箭头代替。

## 注意事项

- **只读**：只读 `HeroController.transform` 和 `GameMap` 的字段，绝不改游戏状态
- **性能**：位置读取必须限流，不能每帧反射（上一轮卡顿就是这么来的）
- 玩家位置只在 `IsSaveLoaded` 且不在过场时才有意义

## 相关文件

| 文件 | 用途 |
|---|---|
| `data/pins.json` | 物品坐标（80 条） |
| `data/scene_zones.json` | 场景 → 区域（546 条） |
| Completionist Map 的 `transition_points.json` | 场景连接图（1597 条），做路线用 |

---

# 地图坐标换算（已求解）

## 结论

```
地图坐标 = pos + 场景局部坐标 × 0.016428
```

`pos` 是「场景原点（左下角）在地图上的位置」，每房间不同，存在
`data/map_transform.json`。系数 0.016428 ≈ 1/60.87。

## 怎么算出来的

不是估的。用 **610 对双向门** 的几何关系拟合：

每个 `transition_points` 入口点都带自己在场景里的局部坐标。
A 场景写着「去 B 的 ep」，B 里同一个 ep 又写回「去 A 的原门」——
两个房间贴图中心的距离，除以两个场景尺寸之和的一半，就是 k。
用 Huber 拟合压低标错的出口，残差中位数 **0.04 地图单位**。

交叉验证：326 个贴图比例与房间一致的场景，用 sprite rect/ppu 除以
场景尺寸得 0.016565，比主结果高 0.8%，正好是地图周围约 1% 的透明描边。

## 原点约定（踩过坑）

`pins.json` 的 x/y 是**以房间中心为原点**的。
而地图房间的 `transform.position` 是贴图锚点，两者差半个房间。

所以不能直接 `transform.position + local*scale`——会整体偏半个房间。
正确做法是用数据里的 `pos`（已经把 `-sceneSize/2 * k` 折进去了）。

## 已知数据瑕疵

80 个 pin 里 78 个有变换数据，其中 **73 个落在房间贴图框内**，
5 个略微越界（0.5–2.5 地图单位）：

| 物品 | 场景 | 越界 |
|---|---|---|
| `Magnetite Dice` | Coral_33 | x 方向 2.47 |
| `Mosscreep Tool 2` | Mosstown_02c | x 方向 1.49 |
| `Zap Imbuement` | Coral_29 | y 方向 0.62 |
| `Extractor` / `Lifeblood Syringe` | Crawl_08 | 各 0.5 |

原因是 `persistent_scenes.json` 里的场景尺寸是**声明值**，
部分场景实际可比声明的大（物品在边界外）。不是换算公式的问题。

---

# 交通方式（电梯 / 铃铛 / 管道）—— 结论：静态数据拿不到

## 查过的类型

| 类型 | 字段 | 能否用于跨场景 |
|---|---|---|
| `LiftStop` | `PosY` / `CallPlates` / `CallTeleportPoint` | ❌ 只有 Y 坐标，是**同一场景内**上下移动 |
| `TravelLocations` | `Bonetown` / `Wilds` / `Belltown` / `Coral` | ⚠️ 只有 4 个点，是快速旅行，不是铃铛网 |
| `TravelLocationInfo` | `TargetScene` / `DirectionTo` / `Cost` | ⚠️ 同上，仅 4 条 |
| `GetTubeTravelScene` | `Location` / `StoreSceneName` | ❌ 运行时从 FSM 取值，无静态数据 |
| `OpenTubeTravelMap` | `SpawnedMap` / `ThisLocation` | ❌ 同上 |
| `BellwayStation` | — | ❌ 类型不存在 |
| `WorldNavigation` | — | ❌ HK1 遗留，无用 |

铃铛站的连接关系存在场景 FSM 的内联动作里（`SetStringValue` / `SendEvent`
这类），UnityPy 读不出 `Fsm.state.actionData` 的具体参数值。
这跟祠坛「哪一处给哪个能力」是同一个限制。

## 目前的处理

`Module.UpdateTracking` 里只显示「下一跳与目标同区域」的路线：

```csharp
var hopUsable = hop != null && hopZone == currentZone;
```

跨区域时只说区域名。理由是**指错方向比不给方向糟**——
比如 Dock_01 → Dock_02b，transition 图算出来会绕回骨之径。

## 如果将来要补

两条路：

1. **运行时抓**：hook `GameMap.GetDirectionBetweenScenes(a, b)`，
   游戏自己有场景间的方向信息，可能在运行时可信。需要真机验证。
2. **运行时观测**：像 `learned_abilities.json` 那样，玩家坐电梯时记录
   「从 A 到 B」，逐步积累真实连接。慢但准。
