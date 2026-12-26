using System;
using System.IO;

namespace NetSpeedTest.Storage;

/// <summary>
/// 用户数据与配置文件的唯一路径来源（P2-1/P3）。
/// 所有需要落盘的服务都从这里取路径，避免各处重复拼 <c>%LOCALAPPDATA%\NetSpeedTest</c>；
/// 测试可传入临时根目录，从而完全不触碰真实用户目录。
/// </summary>
public sealed class AppPaths
{
    /// <summary>用户数据目录名，位于 %LOCALAPPDATA% 下。</summary>
    public const string AppDirectoryName = "NetSpeedTest";

    private static readonly object DefaultLock = new();
    private static AppPaths? _defaultInstance;

    /// <summary>本机默认用户数据目录：<c>%LOCALAPPDATA%\NetSpeedTest</c>。</summary>
    public static string DefaultRootDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppDirectoryName);

    /// <summary>
    /// 进程级默认路径集合。启动时由 <see cref="StartupDataDirectory"/> 选定系统数据目录或程序旁便携目录后，
    /// 通过 <see cref="UseRuntimeRoot"/> 统一接管；未接管时仍为 <c>%LOCALAPPDATA%\NetSpeedTest</c>。
    /// </summary>
    public static AppPaths Default
    {
        get
        {
            lock (DefaultLock)
            {
                return _defaultInstance ??= new AppPaths(DefaultRootDirectory);
            }
        }
    }

    /// <summary>
    /// 把进程级 <see cref="Default"/> 指向启动阶段选定的数据根目录。必须在任何使用者首次读取 Default 之前调用；
    /// <see cref="new AppPaths(string)"/> 创建的独立路径集合不受影响。
    /// </summary>
    internal static void UseRuntimeRoot(string rootDirectory)
    {
        var paths = new AppPaths(rootDirectory);
        lock (DefaultLock)
        {
            _defaultInstance = paths;
        }
    }

    /// <summary>测试清理：撤销运行时接管，下一次读取 Default 恢复为系统默认根（不会删除任何目录/文件）。</summary>
    internal static void ResetRuntimeRootForTests()
    {
        lock (DefaultLock)
        {
            _defaultInstance = null;
        }
    }

    /// <summary>当前进程的 Default 是否已被启动数据目录接管（测试观察用，不触发 Default 初始化）。</summary>
    internal static bool HasRuntimeRoot => _defaultInstance is not null;

    /// <summary>以自定义根目录创建路径集合（测试用临时目录走这里）。</summary>
    public AppPaths(string rootDirectory)
    {
        if (string.IsNullOrWhiteSpace(rootDirectory))
            throw new ArgumentException("根目录不能为空", nameof(rootDirectory));

        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    /// <summary>用户数据根目录。</summary>
    public string RootDirectory { get; }

    /// <summary>用户数据目录（与根目录相同，保留语义化名字）。</summary>
    public string LocalDataDirectory => RootDirectory;

    /// <summary>历史记录与配置档共用同一个 SQLite 数据库。</summary>
    public string DatabasePath => Path.Combine(RootDirectory, "NetSpeedTest.db");

    /// <summary>用户设置的覆盖层 <c>appsettings.json</c>。</summary>
    public string UserSettingsPath => Path.Combine(RootDirectory, "appsettings.json");

    /// <summary>内置 Web 服务器设置 <c>web.json</c>。</summary>
    public string WebSettingsPath => Path.Combine(RootDirectory, "web.json");

    /// <summary>主题选择 <c>theme.json</c>。</summary>
    public string ThemePath => Path.Combine(RootDirectory, "theme.json");

    /// <summary>语言选择 <c>language.json</c>。</summary>
    public string LanguagePath => Path.Combine(RootDirectory, "language.json");

    /// <summary>用户自定义网页资源（覆盖目录），不存在时由使用方按需创建。</summary>
    public string WebOverrideDirectory => Path.Combine(RootDirectory, "wwwroot");

    /// <summary>确保用户数据目录存在，返回其绝对路径。</summary>
    public string EnsureLocalDataDirectory()
    {
        Directory.CreateDirectory(RootDirectory);
        return RootDirectory;
    }

    public override string ToString() => RootDirectory;
}
