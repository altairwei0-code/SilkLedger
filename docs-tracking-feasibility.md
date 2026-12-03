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
