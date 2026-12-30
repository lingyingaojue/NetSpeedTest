using System;
using System.IO;
using System.Linq;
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
        Assert.Contains("SaveSpeedOptions(_options, _settingsStore)", source, StringComparison.Ordinal);
        Assert.Contains("store.SaveAndPublish(candidate, current)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void WebServerService_does_not_write_settings_file_directly()
    {
        var source = ReadAllPartials("WebServerService");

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
        Assert.Contains("_settingsStore.SaveAndPublish", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// 读取某个服务类的全部 partial 文件（<c>&lt;name&gt;.cs</c> + <c>&lt;name&gt;.*.cs</c>）。
    /// 拆分后单看主文件会漏掉真正的实现所在，多个扫描用例都要覆盖整个 partial 集。
    /// </summary>
    private static string ReadAllPartials(string typeName)
    {
        var anchor = ReadmeAssertions.SourceFile(Path.Combine("Services", typeName + ".cs"));
        var directory = Path.GetDirectoryName(anchor)!;
        var files = Directory.GetFiles(directory, typeName + "*.cs");
        Assert.NotEmpty(files);

        var builder = new System.Text.StringBuilder();
        foreach (var file in files.OrderBy(f => f, StringComparer.Ordinal))
            builder.AppendLine(File.ReadAllText(file));
        return builder.ToString();
    }
}
