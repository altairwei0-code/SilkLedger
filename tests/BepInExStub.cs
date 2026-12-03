// 测试项目用的 BepInEx 日志桩。
// SceneGraph.Load 的签名需要 ManualLogSource，但测试里不传日志。
using System;

namespace BepInEx.Logging
{
    public class ManualLogSource
    {
        public string SourceName { get; }
        public ManualLogSource(string name) => SourceName = name;

        public void LogInfo(object data) { }
        public void LogWarning(object data) { }
        public void LogError(object data) { }
    }
}
