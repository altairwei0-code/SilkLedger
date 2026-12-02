# 数据源说明

## 已接入

### data/pins.json —— 物品位置

55 条（工具 36 + 遗物 19），每条含：

```json
{ "id": "Silk Snare", "kind": "Tool", "scene": "Weave_14",
  "zone": "WEAVER_SHRINE", "x": 66.53, "y": 6.716 }
```

来源：从游戏 assetbundle 提取的场景对象层级。用于「按区域聚合」。

**覆盖缺口**：运行时 `GetAllTools()` 返回 65 个工具，这里只有 36 个有位置数据，
另外 29 个（多为商店购买、任务奖励）不在场景里，因此不进区域统计。
`Report.UnmappedItems` 会记录这个差值。

### data/route.json —— 主线推进顺序

14 步，含字段名、中文名、所在区域、获取提示。
这部分是攻略知识，游戏数据里没有，需人工维护。

## 后续可接入

### shops.json（未接入）

31 个商店 / 103 条商品，其中 48 条是工具。字段：

```
Id（商店名）, Items[].SavedItemId, DisplayNameSheet, DisplayNameKey
```

用途：可补上「这个工具在哪买」，但要先建立「商店 → 区域」映射。

### quest_actions.json（未接入）

2699 KB，任务 FSM 动作。可提取任务奖励物品，同样需要区域映射。

### journal_entries.json（未接入）

图鉴条目，与 100% 完成度相关但和「能力/物品收集」是两条线。

## 不接入

`persistent_bools.json`、`playmakers.json`、`health_managers.json` 等
是 Completionist Map 用于画地图针的内部数据，规模大（数 MB）且与
SilkLedger 的目标（文字清单 + 进度导出）无关。
