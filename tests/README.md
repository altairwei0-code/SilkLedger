# 测试

纯逻辑测试，不需要启动游戏。

```bash
dotnet run --project tests
```

覆盖：

- `JsonWriter` 输出能被 `System.Text.Json` 正确解析
- 中文（UTF-8）不损坏
- `MiniJson` 能解析真实的 `data/pins.json`（80 条）和 `data/route.json`（16 步）
- `data/scene_zones.json` / `data/quest_rewards.json` 是合法 JSON
- 边界：空数组、转义字符、负数、科学计数法
- 分类计数断言：Tool=61 / Relic=19
- `Tracker` 的八方向 / 距离 / 高度差 / 同区域判定（33 个断言）
- `SceneGraph` 的真实数据寻路：节点数、双向可达、大小写、不存在场景（7 个断言）

注意：`Tracker.cs` 和 `SceneGraph.cs` 是**直接编译真实源码**来测的，
不是复制品。为此提供了 `UnityShim.cs`（Vector2/Mathf）、
`PinIndexStub.cs`、`BepInExStub.cs` 三个最小替身。

这些不验证游戏内行为（那需要真机），只保证数据交换层不出错。
