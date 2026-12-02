using System;

namespace SilkLedger.Contract;

/// <summary>
/// 宿主与可重载模块之间的契约。
/// 宿主 DLL（SilkLedgerHost）常驻，模块 DLL（SilkLedgerModule）可以反复替换。
///
/// 为什么需要这层：Mono 里程序集一旦加载就无法卸载，
/// 所以"重载插件"实际做法是把会变的部分抽到一个独立 DLL，
/// 换文件后新建 AppDomain 装不进来（Unity 只有一个），
/// 于是采用"每次重载加载新文件副本 + 旧实例停用"的策略。
/// </summary>
public interface IModule
{
    /// <summary>模块启动。宿主传入与游戏交互需要的一切。</summary>
    void Start(IModuleHost host);

    /// <summary>每帧调用。宿主已经包了 try/catch。</summary>
    void Update();

    /// <summary>模块被替换前调用，用来清理自己建的对象。</summary>
    void Stop();

    /// <summary>版本标识，日志里区分新旧。</summary>
    string Version { get; }
}

/// <summary>宿主提供给模块的能力。</summary>
public interface IModuleHost
{
    /// <summary>往 BepInEx 日志写一行。</summary>
    void Log(string message);

    /// <summary>写 warning。</summary>
    void Warn(string message);

    /// <summary>写 error。</summary>
    void Error(string message);

    /// <summary>模块 DLL 所在目录。</summary>
    string ModuleDirectory { get; }

    /// <summary>插件根目录，含 data/ 等资源。</summary>
    string PluginRoot { get; }

    /// <summary>BepInEx 的 config 目录。</summary>
    string ConfigDirectory { get; }

    /// <summary>当前模块 DLL 路径，模块可以据此判断自己被换过。</summary>
    string ModulePath { get; }
}
