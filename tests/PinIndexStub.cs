// 测试项目用的 PinIndex 桩。
// Tracker 有一个重载接收 PinIndex.Pin，测试只用数值重载，
// 但编译仍需要这个类型存在。

namespace SilkLedger
{
    public sealed class PinIndex
    {
        public sealed class Pin
        {
            public string Id = "";
            public string Kind = "";
            public string Scene = "";
            public string Zone = "";
            public float X, Y;
        }
    }
}
