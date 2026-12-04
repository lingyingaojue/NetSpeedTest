using System.IO;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// P1-4 回归：启动前必须能容忍损坏的用户 <c>appsettings.json</c>。
/// 旧实现把坏文件直接交给 ConfigurationBuilder，进程会在启动阶段抛异常；
/// 现在损坏文件改名备份后按内嵌默认值继续启动，<see cref="AppSettingsLoader.Prepare"/> 不抛异常。
/// </summary>
public sealed class AppSettingsLoaderTests : IDisposable
{
    private readonly TempDirectory _tempDir;
    private readonly string _settingsPath;

    public AppSettingsLoaderTests()
    {
        _tempDir = TestPaths.CreateTempDirectory("nst-loader-");
        _settingsPath = Path.Combine(_tempDir.Path, "appsettings.json");
    }

    public void Dispose() => _tempDir.Dispose();

    [Fact]
    public void Prepare_missing_file_reports_missing_without_backup()
    {
        var status = AppSettingsLoader.Prepare(_settingsPath, out var backupPath);

        Assert.Equal(AppSettingsStatus.Missing, status);
        Assert.Null(backupPath);
        Assert.Empty(Directory.GetFiles(_tempDir.Path, "*.corrupt-*"));
    }

    [Fact]
    public void Prepare_accepts_valid_json_object()
    {
        File.WriteAllText(_settingsPath, """
        { "SpeedTest": { "ThreadCount": 64 } }
        """);

        var status = AppSettingsLoader.Prepare(_settingsPath, out var backupPath);

        Assert.Equal(AppSettingsStatus.Ok, status);
        Assert.Null(backupPath);
        Assert.True(File.Exists(_settingsPath));
        Assert.Empty(Directory.GetFiles(_tempDir.Path, "*.corrupt-*"));
    }

    [Fact]
    public void Prepare_backs_up_corrupt_file_without_throwing()
    {
        File.WriteAllText(_settingsPath, "{ \"SpeedTest\": { \"ThreadCount\": ");

        var status = AppSettingsLoader.Prepare(_settingsPath, out var backupPath);

        Assert.Equal(AppSettingsStatus.Corrupt, status);
        Assert.False(string.IsNullOrEmpty(backupPath));
        Assert.True(File.Exists(backupPath!));
        Assert.Contains(".corrupt-", Path.GetFileName(backupPath!), System.StringComparison.Ordinal);
        Assert.False(File.Exists(_settingsPath));
    }
}
