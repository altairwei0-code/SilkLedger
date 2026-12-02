# SilkLedger · 丝歌账本

> 开发交接见 [HANDOFF.md](HANDOFF.md)（当前状态、架构、技巧、下一步）。

《空洞骑士：丝之歌》的进度追踪模组。

## 它做什么

把你在存档里的真实进度导成一份 JSON，供外部工具（网页、桌宠、自己写的面板）读取：

- **14 项主线能力**：已获得 / 未获得，并给出「下一步该拿什么」
- **工具 / 收藏品 / 遗物**：全集目录与已拥有状态逐条比对
- **当前区域与场景**

自动导出：每次换场景写一次文件，无需按键。

## 与游戏内地图 mod 的区别

游戏内地图 mod（如 Completionist Map）把标记画在地图上，视觉侵入性强。
SilkLedger **不改动任何游戏界面**，只把数据输出到文件，由你自己的工具决定怎么呈现。

## 安装

1. 安装 [BepInExPack_Silksong](https://thunderstore.io/c/hollow-knight-silksong/p/silksong_modding/BepInExPack_Silksong/)
2. 把 `SilkLedger.dll` 放进 `Hollow Knight Silksong/BepInEx/plugins/weihua-SilkLedger/`
3. 启动游戏

## 用法

进入存档后自动工作。导出位置：

```
BepInEx/config/SilkLedger/snapshot.json
```

按 `F9` 可随时手动导出。按键可在 `BepInEx/config/io.github.weihua.silkledger.cfg` 里改。

## 输出格式

```json
{
  "scene": "Dock_01",
  "zone": "DOCKS",
  "health": 5,
  "maxHealth": 5,
  "silk": 1,
  "silkMax": 10,
  "geo": 281,
  "nailLevel": 0,
  "heartPieces": 0,
  "completionPercent": 10,
  "playTimeSeconds": 12133,
  "nextAbility": "攀墙跃",
  "abilities": [
    { "field": "hasNeedleThrow", "label": "丝线投掷", "owned": true },
    { "field": "hasWalljump", "label": "攀墙跃", "owned": false }
  ],
  "tools": {
    "owned": 6,
    "total": 65,
    "items": [
      { "id": "Silk Spear", "name": "丝之矛", "owned": true }
    ]
  },
  "collectables": { "owned": 11, "total": 11, "items": [] },
  "relics": { "owned": 0, "total": 19, "items": [] }
}
```

## 安全性

- **只读**：从不写入存档文件
- 唯一的写操作是 `BepInEx/config/SilkLedger/snapshot.json`
- 所有游戏字段访问都是反射 + 空值容错，游戏更新改字段名时降级而不是崩溃

## 已知限制

- Silksong 每次更新可能改动内部字段名，届时需要相应调整
- 区域名来自游戏内部枚举（如 `DOCKS`），中文映射待补

## 开发

```bash
dotnet build -c Release
```

需要 .NET 10 SDK。构建后会自动复制到 `SilksongPath.props` 指定的游戏目录。

## 许可

MIT

## 游戏内面板

按 **F8** 呼出，再按一次关闭。面板显示：

- 当前区域名称与该区域的收集进度
- 该区域还缺哪些物品（逐条列出）
- 主线能力清单（✓ 已获得 / ○ 未获得）

按 **← / →** 切换查看其他区域。

面板使用游戏自带的中文字体，风格贴近原生 UI，不额外占用画面。
