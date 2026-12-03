# 代码审计（2026-12-03）

> 原计划由一个子代理做完整审计，但它超时没产出。以下是主代理做的检查，
> 重点放在「机械可查」的问题（数量、模式、预算），不是人肉通读。

## 已修

### 1. 日志监听器泄漏（高）

`Module.MakeLogSource` 每次调用都 `new ManualLogSource` 并
`Logger.Sources.Add`，而 `Start()` 里有 **10 处**调用。
每按一次 F12 就多注册 10 个监听器：

- 日志重复输出（同一条打 10 次、20 次…）
- 内存缓慢增长
- 后期日志文件急剧膨胀

**已修**：改为先去 `Logger.Sources` 找同名的复用。
不能用静态 `Lazy<T>` 缓存——热重载会加载新程序集，静态字段重新初始化，
反而会再注册一遍。

## 待确认（需要真机或更多数据）

### 2. 5 个 pin 坐标越出房间框（低）

80 个 pin 里 78 个有地图变换数据，其中 73 个落在房间贴图框内。
5 个越界 0.5–2.5 地图单位：

| 物品 | 场景 | 越界 |
|---|---|---|
| `Magnetite Dice` | Coral_33 | x 2.47 |
| `Mosscreep Tool 2` | Mosstown_02c | x 1.49 |
| `Zap Imbuement` | Coral_29 | y 0.62 |
| `Extractor` / `Lifeblood Syringe` | Crawl_08 | 各 0.5 |

原因判断：`persistent_scenes.json` 的场景尺寸是**声明值**，部分场景实际
比声明的大（物品在边界外）。不是换算公式的问题，标点会略微偏出贴图。

### 3. 跨程序集静态事件残留（中，已缓解）

`QuickMapWatcher.Changed` 是静态事件，热重载后新程序集有自己的静态字段，
而旧 Harmony patch 仍指向旧程序集的 `OnOpen`。

`Stop()` 里 `Uninstall()` 会 `UnpatchSelf()`，且 host 在加载新模块前先调
`Stop()`，所以正常流程下没问题。但如果热重载时 `Stop()` 抛异常，
旧 patch 会残留，`IsOpen` 永远读到 false。

目前没有订阅者，影响有限。若将来要加订阅，需要额外处理。

## 已验证没问题

- **UI 布局预算**：列表区 598px = 15.7 行，最坏情况 8 行 304px，
  余量 293px。不会溢出。
- **每帧路径**：`Update()` 里的重活都有限流
  （`LearnAbilities` 0.5s / `UpdateTracking` 0.2s / 场景检查 0.5s），
  反射查找有 `MemberCache` 缓存。
- **Harmony 清理**：`UnpatchSelf()` 存在且在正确时机调用。
- **事件订阅**：`QuickMapWatcher.Changed` 无订阅者，无泄漏。
- **异常隔离**：`Update()` 外层 try/catch 且带「只报一次」抑制，
  不会刷屏也不会打断游戏主循环。

## 反射调用的正确性（人工核对过）

传参给枚举类型的方法必须用 `DefaultOf(ParameterType)`，不能传字面量：

| 方法 | 参数类型 | 现状 |
|---|---|---|
| `CollectableItem.GetDisplayName(ReadSource)` | 枚举 | 已用 DefaultOf |
| `CollectableItem.GetIcon(ReadSource)` | 枚举 | 已用 DefaultOf |
| `ToolItem.GetInventorySprite(IconVariants)` | 枚举 | 已用 DefaultOf |
| `CollectableItem.GetCollectionIcon()` | 无参 | 直接调用 |
| `CollectableItem.GetPopupIcon()` | 无参 | 直接调用 |

字段名核对（对照 Assembly-CSharp 元数据）：

| 类型 | 字段 | 状态 |
|---|---|---|
| `InventoryWideMap` | `fadeGroup`（小写） | 正确 |
| `NestedFadeGroupBase` | `alpha` / `AlphaTotal` | 正确 |
| `CollectableItemStates` | `states : ItemState[]` | 正确 |
| `ItemState` | `Icon : Sprite` / `Test : PlayerDataTest` | 正确 |
| `CollectableItemStack` | `singleIcons : Sprite[]` | 正确 |

## 空 catch 的数量

31 个空 `catch { }`，85 个 catch 总计。

这些**是有意为之**：mod 的设计原则是「绝不把异常抛进游戏主循环」。
逐个改成打日志反而会刷屏（有些路径每帧都走）。但关键路径
（数据加载、图标/名字解析）已经单独加了日志。
