# 数据源说明

## 数据文件

| 文件 | 内容 | 来源 |
|---|---|---|
| `data/pins.json` | 物品位置（80 条：61 工具 + 19 遗物） | `tools/build_pins.py` 生成 |
| `data/pins_unlocated.json` | 没有位置数据的物品 | 同上 |
| `data/scene_zones.json` | 场景 → MapZone（546 个场景） | `tools/extract_scene_zones.py` 从 assetbundle 抽 |
| `data/quest_rewards.json` | 任务 → 奖励物品（24 条） | `tools/extract_quest_rewards.py` 抽 |
| `data/route.json` | 主线推进顺序（14 步） | 人工维护（攻略知识） |

前四个都能从游戏文件重新生成，**不要手改**；`route.json` 是攻略知识，手工维护。

## pins.json 的字段

```json
{ "id": "Silk Snare", "kind": "Tool", "scene": "Weave_14",
  "zone": "WEAVER_SHRINE", "x": 66.53, "y": 6.716, "src": "pickup" }
```

`src` 说明这条位置是怎么来的：

| src | 含义 |
|---|---|
| `pickup` | 场景里直接能捡到 |
| `grant` | NPC 对话 / FSM 直接给 |
| `quest` | 任务奖励 |
| `ability` | 能力类工具的学习地点 |
| `shop` | 商店货架上买到（坐标是摊位位置） |

## 为什么区域要单独抽

游戏里 `_SceneManager.mapZone` 才是每个场景的真实归属区域。按场景名前缀猜会错——
比如 `Arborium_07` 前缀看着像树园，实际属于咏歌之城；`Coral_42` 在判官阶梯而不是珊瑚峡谷。

模块里「当前区域」用的是游戏自己的 `GameMap.GetMapZoneFromSceneName`，
所以 `pins.json` 的 `zone` 必须和它一致，否则面板上的区域进度会对不上。
`build_pins.py` 会用 `scene_zones.json` 强制校正所有条目的区域。

## 覆盖情况

运行时 65 个工具里，61 个有位置数据。剩下 4 个（见 `pins_unlocated.json`）：

| 物品 | 为什么没有位置 |
|---|---|
| `Silk Spear` | 开局教程自动学会，没有实体拾取点 |
| `Silk Charge` | 通过某个能力解锁，数据里没有对应的场景动作 |
| `Thread Sphere` | 同上 |
| `Mosscreep Tool 1` | 是 Mosscreep Tool 2 的前置，被后者替换，没有独立拾取点 |

这 4 个仍然会出现在「工具 6/65」的总数里，只是不计入任何区域的缺失列表。
面板底部会显示「另有 N 件无位置，未计入区域」。

## 重新生成

```bash
# 依赖
python3 -m venv /tmp/upy && /tmp/upy/bin/pip install UnityPy dnfile

GAME="/mnt/d/GAME/steamapps/common/Hollow Knight Silksong"

# 1. 场景 → 区域
/tmp/upy/bin/python tools/extract_scene_zones.py --game "$GAME"

# 2. 任务 → 奖励
/tmp/upy/bin/python tools/extract_quest_rewards.py --game "$GAME"

# 3. 合并成 pins.json
python3 tools/build_pins.py --cmap /tmp/ssmod/cmap/CompletionistMap \
        --snapshot "$GAME/BepInEx/config/SilkLedger/snapshot.json"
```

`--cmap` 指向 Completionist Map 的解包目录（见 HANDOFF.md 下载方法）。
`--snapshot` 用来对齐运行时真实的工具 ID 列表；没有就退而用 `/tmp/toolitems.json`。

## 上游数据源（Completionist Map）

Yoraiz0r-Completionist_Map 1.0.3 解包目录里用到这几个文件：

| 文件 | 用途 |
|---|---|
| `item_locations.json` | 场景里的拾取物（232 条） |
| `shops.json` | 31 个商店 / 103 条商品 |
| `item_fsm_actions.json` | FSM 直接发物品 / 解锁工具 |
| `quest_actions.json` | 任务接取/交付的 NPC 位置 |
| `playmakers.json` | PlayerData 开关被点亮的位置（能力旗标） |

这几个文件体积大（合计约 40 MB），不进仓库，需要时重新下载。
