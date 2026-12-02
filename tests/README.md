# 测试

纯逻辑测试，不需要启动游戏。

```bash
dotnet run --project tests
```

覆盖：

- `JsonWriter` 输出能被 `System.Text.Json` 正确解析
- 中文（UTF-8）不损坏
- `MiniJson` 能解析真实的 `data/pins.json`（80 条）和 `data/route.json`（14 步）
- `data/scene_zones.json` / `data/quest_rewards.json` 是合法 JSON
- 边界：空数组、转义字符、负数、科学计数法
- 分类计数断言：Tool=61 / Relic=19

这些不验证游戏内行为（那需要真机），只保证数据交换层不出错。
