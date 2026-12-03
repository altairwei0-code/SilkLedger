# 更新日志

## 0.3.0

### 新增：位置追踪

全部用**方向键 + Enter**，不占用 WASD/JKL（主人这些键都绑了别的）：

- `← →` 换区域
- `↑ ↓` 移动光标（视图跟着滚，一条条按到底就能看完全部）
- `Enter` 确认追踪（再按一次同一条 = 取消）

只在**打开地图（TAB）时**才在面板底部显示「追踪：→ 正右 42m，高 12m」。

- 只在看地图时显示 —— 平时完全不出现，不破坏沉浸感（主人明确要求）
- 同场景：八方向箭头 + 直线距离 + 高度差
- 跨场景：只说明「在某个区域」，不算直线（跨场景没有意义）
- 坐标参考系已核实：pins 标注值与场景 Transform 误差 0.004

新增 `data/scene_graph.json`（553 场景 / 675 边）和 `tools/build_scene_graph.py`，
为后续跨场景路线做准备。最大连通分量 536，`Dock_01 → Bone_01` 已验证连通。

### 能力追踪

面板改成**单一列表**：当前区域的缺失物品在前，未获得的能力在后，
`↑↓` 一路选下去就行，不用翻页（主人要求）。

`← →` 仍然只换区域。

能力没有坐标，分三档说：
- 同房间 → 「就在这个房间」
- 同区域 → 「同区域，换房间找」（有场景数据时给同区域内的下一跳）
- 跨区域 → 「在深坞」

`data/route.json` 补了 `scene` 字段（16 个能力里 9 个能确定具体场景，
从 playmakers 的 hasXxx 开关位置读出来的）。

### 修复：日志监听器泄漏

`MakeLogSource` 每次调用都新建一个 `ManualLogSource` 并加进
`Logger.Sources`，而 `Start()` 里有 10 处调用。
每按一次 F12 就多注册 10 个监听器 —— 日志重复输出、内存缓慢增长。

改为先去 `Logger.Sources` 找同名的复用。不能用静态 Lazy 缓存：
热重载会加载新程序集，静态字段重新初始化，反而会再注册一遍。

### QuickMap 地图标记

追踪目标会在地图上画一个绿点 + 名字。

原理：地图上每个房间是 GameMapScene 组件（自带 transform），
目标的地图位置 = 房间贴图位置 + 场景内局部坐标。

没直接用 `GameMap.GetMapPosition`——那个方法要 5 个参数、其中两个是
bounds 输出，语义靠猜；手工算更直白也能自己验证。

房间在地图上未解锁时不画点（避免剧透未探索区域）。

### 追踪改进

- 同区域不同房间不再显示「不在本场景」。人在 Dock_01、燧石板在 Dock_02b，
  两者都是深坞 —— 现在显示「同区域，换房间找」。
- 跨房间时给下一跳场景名，但**只信同区域内的**。原因：场景连接图
  （transition_points）不含电梯 / 铃铛 / 管道这类交通方式，跨区域算出来的
  路线可能绕远甚至反向（实测 Dock_01 → Dock_02b 会绕回骨之径）。
  与其指错方向，不如只说区域名。

### 修复（本地化补漏）

- `Lifeblood Syringe` / `Flea Brew` 显示英文：这两个工具在 toolitems.bundle 里
  `displayName` 是 **null**（不是空的 LocalisedString，是压根没有这个值），
  游戏本身就没给中文名。新增 `ItemAliases` 手工补译
  （生命之血注射器 / 跳蚤酿）。
  仅限「确认游戏无本地化名」的条目——有名字却翻译不出来属于解析 bug，
  该去修解析而不是硬编码。

### 性能（修卡顿）

游戏里出现约半秒一次的规律卡顿，三个原因都在每帧路径上：

- **自动导出没有限流**：`_nextAuto` 只在换场景时推进，场景不变时每帧都会
  往下跑到 `SceneOf()` —— 那是在遍历 `AppDomain.GetAssemblies()` 做反射。
  加 `SceneCheckInterval`（0.5 秒）独立限流。
- **能力学习跑完整快照**：每 0.25 秒执行一次 `Build()`，把 65 工具 + 87 收藏
  + 21 遗物全部反射取值 + 取 Sprite + 查本地化，一次上百毫秒。
  改为新增的 `ReadAbilityFlags()`，只读 14 个布尔值。
- **反射查找无缓存**：`Member()` 每次都要现场走一遍父类链找字段/属性。
  按 (类型, 名称) 缓存 `FieldInfo`/`PropertyInfo`；`GameManager.sceneName`
  也单独缓存字段句柄。

### 修复

- 能力来源记录在热重载后会误判：基线只存在进程内，F12 重载新建实例后
  基线丢失，已拥有的能力全被当成「刚解锁」记到当前场景
  （实测把丝线投掷 / 羽笔 / 疾冲全记成「深坞」）。
  首次观察改为「已拥有的一律进基线、绝不写盘」，并在日志里明确说明。
- 收集品图标：`GrabIcon` 只查顶层字段，而图标实际在 `states[].Icon` /
  `singleIcons[]` 里，导致 Dresses / Quill / Slab Key / Silk Grub 等 8 个没图标。
  改为优先调游戏自带的 `GetCollectionIcon` / `GetPopupIcon`，再退回状态列表。
- 反射调用参数类型不对，是一整类 bug：
  - `CollectableItem.GetDisplayName(ReadSource)` 传 false
  - `CollectableItem.GetIcon(ReadSource)` 传 false
  - `ToolItem.GetInventorySprite(IconVariants)` 传 null
  枚举是值类型，装不进去就抛 ArgumentException，外面 `catch {}` 一包，
  三处全部静默失效。`GetDisplayName` 失效导致 Dresses / Blue Goop Jar /
  Slab Key 显示英文内部名。
  统一改为 `DefaultOf(ParameterType)`：枚举取 0 号值，其它值类型用
  Activator，引用类型 null。
- 收集品名字：`CollectableItemStates` 顶层 `displayName` 是空的，
  真名在 `states[].DisplayName`。`LocalisedName` 补上这条回退。
- 区域名漏出哨兵串：`Language.Get` 查不到 key 时返回 `#!#KEY#!#`，
  代码只判 null/空，面板上直接显示成 `#!#CORAL_CAVERNS#!#`。
  加 `IsLocalized()` 判断，查不到就走 `ZoneNames` 兜底（珊瑚洞窟）。
- 同名物品分不清：白愈厅有 2 个「圣咏诫律」、深渊有多个「骨卷轴」，
  面板两行完全一样。现在同区域内重名的会在后面补场景名。
- `build_pins.py` 把 `pins.json` 当输入时会继承误写入的条目，现在只接受
  能从数据源重新推导出来的记录。
- 面板高度固定 707px（列表区约 598px），加了滚动提示行后 6 条会溢出到框外。
  缺失列表改为 5 条、能力流程改为 4 步，最坏情况 570px，留 28px 余量。

### 新增

- 面板 `↑ ↓` 滚动缺失列表，标题右侧显示「3/20」区域位置
- 运行时能力来源记录：`hasXxx` 首次变 true 时把场景写进
  `learned_abilities.json`，供 `build_pins.py --learned` 回填
  （织巢尖塔那三个能力静态数据读不出地点）
- `pins_unlocated.json` 每条带 `reason`，写清为什么没有位置
- 主线能力补上 `hasDoubleJump`（二段跃）和 `hasSilkBossNeedle`（苍白之爪），
  route.json 从 14 步扩到 16 步。这两个字段在 PlayerData 里确实存在，
  以前漏了没进面板

## 0.2.0

### 数据

- `pins.json` 从 55 条补到 80 条（61 工具 + 19 遗物），工具覆盖率 36/65 → 61/65
- 新增 `data/scene_zones.json`：546 个场景 → 区域，直接从游戏的 `_SceneManager.mapZone` 抽
- 新增 `data/quest_rewards.json`：24 条任务奖励，从 `quests.bundle` 的 `rewardItem` 解析
- 新增 `data/pins_unlocated.json`：记录确实没有位置数据的物品，不静默丢弃
- 修正 18 条原有位置记录的区域归属（按场景名前缀猜是错的，
  如 `Arborium_07` 实际在咏歌之城、`Coral_42` 在判官阶梯）
- 每条 pin 带 `src` 字段标明来源：拾取 / NPC给 / 任务奖励 / 能力 / 商店

### 新增工具

- `tools/extract_scene_zones.py`：从 assetbundle 抽场景→区域
- `tools/extract_quest_rewards.py`：从任务资源抽奖励物品
- `tools/build_pins.py`：把上面几份数据合并成 `pins.json`

### 修复

- 能力来源记录在热重载后会误判：基线只存在进程内，F12 重载新建实例后
  基线丢失，已拥有的能力全被当成「刚解锁」记到当前场景
  （实测把丝线投掷 / 羽笔 / 疾冲全记成「深坞」）。
  首次观察改为「已拥有的一律进基线、绝不写盘」，并在日志里明确说明。

- `Report.UnmappedItems` 之前只声明从不赋值，面板「缺位置数据」提示永远不显示

## 0.1.0

首个可用版本。

### 功能

- 读取存档真实进度：血量、丝量、货币、钉等级、完成度、游玩时长
- 14 项主线能力开关检测
- 工具 / 收藏品 / 遗物 全集与已拥有状态交叉比对
- 按区域聚合：每区共几件、已收几件、还缺哪些
- 主线能力流程指引：按攻略顺序标出"下一步该拿什么"
- 游戏内面板（F8 呼出，Q/E 切区域）
- JSON 导出，供外部工具读取

### 安全

- 全程只读，从不写入存档
- 唯一写操作是 `BepInEx/config/SilkLedger/snapshot.json`
- 全链路异常保护，mod 出错不会打断游戏主循环
- 游戏更新导致字段改名时降级而非崩溃

### 已知限制

- 面板实际渲染效果未经真机验证
- 物品 ID 匹配依赖归一化（去空格/下划线），游戏内部命名若差异过大会漏匹配
- route.json 的推进顺序基于攻略知识，可能与实际路线有出入
