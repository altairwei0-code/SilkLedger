# HANDOFF — SilkLedger 交接文档

最后更新：2026-12-02 23:52

## 一句话状态

面板已经能用了：区域收集进度、逐条缺失物品（带游戏内图标和中文名）、主线能力流程指引，全部正常。
**卡点：位置数据只有 55 条，运行时全集有 65 工具 + 87 收集品 + 21 遗物，缺 29 个工具的位置。**

## 仓库

https://github.com/altairwei0-code/SilkLedger （public，最新 `7a8f3528`）

本地：`~/projects/SilkLedger`
游戏：`D:\GAME\steamapps\common\Hollow Knight Silksong`（build 1.0.30000，Unity 6000.0.50，Mono）

## 架构（重要，别改错）

三层拆分，为了热重载：

```
contract/  SilkLedger.Contract.dll   IModule / IModuleHost 接口
host/      SilkLedger.dll            宿主，常驻，只做加载和转发
module/    SilkLedgerModule.dll      全部业务代码，可反复替换
```

**Mono 不能卸载程序集**，所以模块重载的做法是：复制成 `SilkLedgerModule.N.dll` 再 `Assembly.LoadFrom`。

### 目录约定（踩过坑）

```
BepInEx/plugins/weihua-SilkLedger/
  SilkLedger.dll              宿主
  SilkLedger.Contract.dll     接口
  data/pins.json              位置数据 ← 模块用 host.PluginRoot 找
  data/route.json             能力流程
  module/SilkLedgerModule.dll 业务模块 ← 模块用 host.ModuleDirectory 找
```

`PluginRoot` 是插件根，`ModuleDirectory` 是它下面的 `module/`。
曾经因为两者混用导致 `pins.json` 找不到、区域列表整块变空。

## 开发流程

```bash
cd ~/projects/SilkLedger
./deploy.sh          # 编译三个项目 + 部署
```

然后在游戏里按 **F12** 重载模块。**不用重启游戏**（除非改了 contract 或 host）。

`deploy.sh` 已处理 Windows 文件锁：写临时文件再 `mv` 原子替换。

## 快捷键

| 键 | 作用 |
|---|---|
| F8 | 开关面板 |
| F9 | 手动导出 snapshot.json |
| F10 | 本地化诊断（打印所有 sheet 和 key） |
| F12 | 热重载模块 |
| ← → | 面板内切换区域 |

## 关键技术结论（都实测过）

### 1. 游戏不用 TMP，用系统字体

日志证据：`FontManager.fallbacks` 无字体、场景 `TMP_Text.font` 为 null、
`Resources` 里 `TMP_FontAsset` 为 0、`TMP_Settings` 抛 NRE。

**解决方案**：`UnityEngine.UI.Text` + `Font.CreateDynamicFontFromOSFont("Microsoft YaHei UI")`。

### 2. 本地化走 Language.Get(key, sheet)

```
TeamCherry.Localization.Language.Get(key, sheet)
```

实测可用的 sheet：

| sheet | 用途 | 例子 |
|---|---|---|
| `Map Zones` | 区域名，key 就是 MapZone 枚举名 | `DOCKS` → "深埠" |
| `Tools` | 工具名 | `SILKSHOT_NAME` → "丝弹" |
| `UI` | 通用物品 | `INV_NAME_QUILL` |

`Language.Get` 查不到会返回 `"#!#KEY#!#"`，要判断这个前缀。

### 3. displayName 是 LocalisedString 值类型

不是 string，`as string` 永远 null。要读 `.Sheet` 和 `.Key` 再查表。

### 4. 遗物的名字和图标都不在自己身上

```
CollectableRelic 只有: description, RelicType, ...
名字在: RelicType.typeName
图标在: RelicType.typeIcon
```

### 5. 库存读法

```
PlayerData.Tools.RuntimeData        Dictionary<string, Data>  ← 已拥有
PlayerData.Collectables.RuntimeData 同上
PlayerData.Relics.RuntimeData       同上
```

优先用容器自带的 `Enumerate()` 方法，失败再直读字段。

### 6. 区域聚合必须以位置表为外层循环

```
✓ for pin in pins: 查 ownedIds 里有没有
✗ for item in items: 查 pins 里有没有   ← 名字对不上就整条丢失
```

## 当前数据

### data/pins.json（55 条）

```json
{ "id": "Silk Snare", "kind": "Tool", "scene": "Weave_14",
  "zone": "WEAVER_SHRINE", "x": 66.53, "y": 6.716 }
```

来源：从游戏 assetbundle 提取场景对象层级。
**只有 36 个工具有位置，运行时 65 个 → 缺 29 个。**

### data/route.json（14 步）

主线能力推进顺序，人工维护（攻略知识）。

## 日志实测（最近一次）

```
[snap] Tool 目录 65 条，已拥有 6，带图标 65
[snap] Collectable 目录 87 条，已拥有 11，带图标 79
[snap] Relic 目录 21 条，已拥有 0，带图标 21
[snap] 区域聚合: 位置表 55 条，匹配已拥有 3
```

## 面板参数（主人确认过的值）

```
行高 38 / 图标 34px / 标题 26 / 区域行 19 / 正文 19 / 提示 15
框范围 0.625–0.972 × 0.20–0.855
缺失列表 6 条 / 能力流程 5 步
```

## 下一步（按价值排序）

### ① 补全 29 个缺失的工具位置 ← 主要任务

目标：让 `pins.json` 覆盖运行时全部物品。

可用的数据源（已下载在 `/tmp/ssmod/cmap/CompletionistMap/`）：

| 文件 | 内容 |
|---|---|
| `item_locations.json` | 232 条，我们已提取 55 条 |
| `shops.json` | 31 个商店 / 103 条商品，48 条是工具 |
| `quest_actions.json` | 任务奖励 |
| `chest` 相关 | 宝箱物品 |

思路：从 `shops.json` 和 `quest_actions.json` 补「哪些工具在哪买/哪得」，
再建立「商店 → 区域」映射。

### ② 补齐 8 个缺图标的收集品

`Dresses`、`Tool Pouch&Kit Inv`、`Quill`、`Cog Heart Pieces`、
`Blue Goop Jar`、`Slab Key`、`Growstone`、`Silk Grub`

这些可能在别处有图标，或本来就没有。

### ③ 面板交互

- 上下方向键滚动
- 显示「3/20」区域位置
- 主线和收集品分栏

## 注意事项

- **绝不要自动点击游戏界面进存档**：曾两次覆盖主人存档，全靠备份救回
- 存档备份在 `~/inbox/游戏存档备份/`
- 插件全程只读，唯一写操作是 `BepInEx/config/SilkLedger/snapshot.json`
- 改 contract 或 host 后必须重启游戏；只改 module 可以 F12 热重载
