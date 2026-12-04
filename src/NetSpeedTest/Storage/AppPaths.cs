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

    private static readonly Lazy<AppPaths> DefaultInstance = new(() => new AppPaths(DefaultRootDirectory));

    /// <summary>本机默认用户数据目录：<c>%LOCALAPPDATA%\NetSpeedTest</c>。</summary>
    public static string DefaultRootDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppDirectoryName);

    /// <summary>进程级默认路径集合。</summary>
    public static AppPaths Default => DefaultInstance.Value;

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
