using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using SilkLedger.Contract;
using UnityEngine;

namespace SilkLedger.Host;

/// <summary>
/// 常驻宿主。它自己不含业务逻辑，只负责：
///   1. 监听 module 目录下的 SilkLedgerModule.dll 变化
///   2. 按 F12 重载模块（加载新文件副本，停用旧实例）
///   3. 把 Update / 日志 / 路径转发给当前模块
///
/// 这样改代码后不用重启游戏：重新编译 → 按 F12 → 立即生效。
/// </summary>
[BepInAutoPlugin(id: "io.github.weihua.silkledger")]
public partial class SilkLedgerHostPlugin : BaseUnityPlugin, IModuleHost
{
    private ConfigEntry<KeyCode> _reloadKey = null!;
    private ConfigEntry<bool> _autoReload = null!;

    private IModule? _module;
    private string? _modulePath;
    private DateTime _loadedWriteTime;
    private int _reloadCount;

    // 已加载过的文件副本路径，避免重复加载同名文件
    private readonly List<string> _loadedCopies = new();

    /// <summary>插件根目录（含 data/）。模块 DLL 放在其下的 module/。</summary>
    public string PluginRoot =>
        Path.GetDirectoryName(Info.Location) ?? ".";

    /// <summary>模块 DLL 所在目录。</summary>
    public string ModuleDirectory => Path.Combine(PluginRoot, "module");

    public string ConfigDirectory => Paths.ConfigPath;

    public string ModulePath => _modulePath ?? "";

    private void Awake()
    {
        _reloadKey = Config.Bind("HotReload", "Reload Key", KeyCode.F12,
            "按这个键重载模块（不用重启游戏）");

        _autoReload = Config.Bind("HotReload", "Auto Detect", true,
            "检测到 module DLL 变化时提示按 F12 重载");

        Logger.LogInfo($"[host] SilkLedger 宿主已加载，模块目录 {ModuleDirectory}");
        LoadModule();
    }

    private void Update()
    {
        try
        {
            if (Input.GetKeyDown(_reloadKey.Value))
            {
                LoadModule();
                return;
            }

            if (_autoReload.Value && _modulePath != null && HasModuleChanged())
                Logger.LogInfo("[host] 检测到新版本的模块，按 F12 重载");

            _module?.Update();
        }
        catch (Exception e)
        {
            Logger.LogError($"[host] Update 出错: {e}");
        }
    }

    private bool HasModuleChanged()
    {
        try
        {
            var src = Path.Combine(ModuleDirectory, "SilkLedgerModule.dll");
            return File.Exists(src) && File.GetLastWriteTimeUtc(src) != _loadedWriteTime;
        }
        catch { return false; }
    }

    private void LoadModule()
    {
        try
        {
            var src = Path.Combine(ModuleDirectory, "SilkLedgerModule.dll");
            if (!File.Exists(src))
            {
                Logger.LogWarning($"[host] 找不到模块: {src}");
                return;
            }

            // 停用旧实例
            try { _module?.Stop(); }
            catch (Exception e) { Logger.LogWarning($"[host] 旧模块 Stop 异常: {e.Message}"); }
            _module = null;

            _loadedWriteTime = File.GetLastWriteTimeUtc(src);

            // 复制成唯一文件名再加载：同名程序集加载第二次会被 Mono 拒绝
            var copy = Path.Combine(ModuleDirectory,
                $"SilkLedgerModule.{++_reloadCount}.dll");
            File.Copy(src, copy, true);
            _loadedCopies.Add(copy);

            var asm = Assembly.LoadFrom(copy);
            var type = asm.GetTypes().FirstOrDefault(t =>
                typeof(IModule).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface);

            if (type == null)
            {
                Logger.LogError("[host] 模块里没有 IModule 实现");
                return;
            }

            var instance = (IModule)Activator.CreateInstance(type)!;
            instance.Start(this);

            _module = instance;
            _modulePath = copy;

            Logger.LogInfo($"[host] 模块已加载 v{instance.Version}（第 {_reloadCount} 次）");
        }
        catch (Exception e)
        {
            Logger.LogError($"[host] 加载模块失败: {e}");
        }
    }

    // ---------- IModuleHost ----------

    public void Log(string message) => Logger.LogInfo(message);
    public void Warn(string message) => Logger.LogWarning(message);
    public void Error(string message) => Logger.LogError(message);
}
