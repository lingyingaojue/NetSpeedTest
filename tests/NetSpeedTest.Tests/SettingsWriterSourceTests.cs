using System;
using System.IO;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// P1-4 架构守卫：用户设置只能由 Storage 层写入。
/// 设置页与 Web 服务直接写 <c>appsettings.json</c> 是这次重复实现与损坏配置的根因，
/// 一旦有人把写入代码搬回这两个文件，这里先红。
/// </summary>
public class SettingsWriterSourceTests
{
    [Fact]
    public void SettingsViewModel_does_not_write_settings_file_directly()
    {
        var source = ReadmeAssertions.ReadSourceFile(Path.Combine("ViewModels", "SettingsViewModel.cs"));

        Assert.DoesNotContain("appsettings.json", source, StringComparison.Ordinal);
        Assert.DoesNotContain("File.WriteAllText", source, StringComparison.Ordinal);
        Assert.Contains("_settingsStore.Save", source, StringComparison.Ordinal);
    }

    [Fact]
    public void WebServerService_does_not_write_settings_file_directly()
    {
        var source = ReadmeAssertions.ReadSourceFile(Path.Combine("Services", "WebServerService.cs"));

        // 设置文件路径只允许出现在 Storage 层；这里不该再出现任何配置文件名。
        Assert.DoesNotContain("appsettings.json", source, StringComparison.Ordinal);
        Assert.DoesNotContain("web.json", source, StringComparison.Ordinal);
        // 速度设置的写入随 API 处理器迁到分派层（E2b），这里只剩 Web 服务器自己状态的写入。
        Assert.Contains("_webSettingsStore.Save", source, StringComparison.Ordinal);
    }

    [Fact]
    public void WebApiDispatcher_does_not_write_settings_file_directly()
    {
        var source = ReadmeAssertions.ReadSourceFile(Path.Combine("Services", "Web", "WebApiDispatcher.cs"));

        Assert.DoesNotContain("appsettings.json", source, StringComparison.Ordinal);
        Assert.DoesNotContain("web.json", source, StringComparison.Ordinal);
        Assert.Contains("_settingsStore.Save", source, StringComparison.Ordinal);
    }
}
