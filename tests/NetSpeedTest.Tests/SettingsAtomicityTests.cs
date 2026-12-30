using System.IO;
using System.Text.Json;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Web;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class SettingsAtomicityTests
{
    [Fact]
    public void Desktop_rejects_invalid_durations_and_failed_writes_before_publishing()
    {
        using var ctx = new WebApiTestContext();
        var vm = (SettingsViewModel)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(SettingsViewModel));
        vm.ThreadCount = 42;
        vm.TestTimeoutSec = 10;
        vm.AverageDelaySec = 30;
        vm.IncludeVirtualAdapters = true;
        vm.JitterTargetHost = "8.8.8.8";
        vm.PacketLossTargetHost = " ";
        var before = JsonSerializer.Serialize(ctx.Options);
        int notifications = 0;
        ctx.Options.AdapterFilterChanged += () => notifications++;
        Assert.Equal("Set_InvalidDuration", vm.SaveSpeedOptions(ctx.Options, ctx.Store));
        Assert.False(File.Exists(ctx.Paths.UserSettingsPath));
        vm.TestTimeoutSec = 30;
        Directory.CreateDirectory(ctx.Paths.UserSettingsPath + ".tmp");
        Assert.Equal("Set_SaveFailed", vm.SaveSpeedOptions(ctx.Options, ctx.Store));
        Assert.Equal(before, JsonSerializer.Serialize(ctx.Options));
        Assert.Equal(0, notifications);
        Directory.Delete(ctx.Paths.UserSettingsPath + ".tmp");
        Assert.Null(vm.SaveSpeedOptions(ctx.Options, ctx.Store));
        Assert.Equal(1, notifications);
        Assert.Equal(42, ctx.Options.ThreadCount);
        Assert.Equal("8.8.8.8", ctx.Options.PacketLossTargetHost);
    }

    [Fact]
    public void Rejected_confirmation_cannot_overwrite_an_interleaved_save_and_releases_the_writer()
    {
        using var ctx = new WebApiTestContext();
        var other = new SpeedTestOptions { ThreadCount = 33 };
        bool? interleaved = null;
        Assert.False(ctx.Store.Save(ctx.Options, () =>
        {
            interleaved = ctx.Store.Save(other);
            return false;
        }));
        Assert.False(interleaved);
        Assert.False(File.Exists(ctx.Paths.UserSettingsPath));
        Assert.True(ctx.Store.Save(other));
    }

    [Theory]
    [InlineData("""{"threadCount":17,"testTimeoutSec":10,"averageDelaySec":30,"includeVirtualAdapters":true,"theme":"Light","language":"EnUS","webServerEnabled":true}""")]
    [InlineData("""{"threadCount":17,"compensationEnabled":"invalid"}""")]
    [InlineData("""{"threadCount":17,"includeVirtualAdapters":true,"theme":"Light","webServerEnabled":"invalid"}""")]
    public async Task Invalid_post_leaves_all_fields_and_effects_untouched(string body)
    {
        using var ctx = new WebApiTestContext();
        Assert.True(ctx.Store.Save(ctx.Options));
        var before = JsonSerializer.Serialize(ctx.Options);
        var originalFile = File.ReadAllText(ctx.Paths.UserSettingsPath);
        var notifications = 0;
        ctx.Options.AdapterFilterChanged += () => notifications++;

        var result = await ctx.DispatchAsync("POST", "/api/settings", body);

        Assert.Equal(400, result.Status);
        Assert.Equal(before, JsonSerializer.Serialize(ctx.Options));
        Assert.Equal(originalFile, File.ReadAllText(ctx.Paths.UserSettingsPath));
        Assert.Equal(0, notifications);
        Assert.Empty(ctx.Host.AppearanceCalls);
        Assert.Equal(0, ctx.Server.EnableCalls);
        Assert.Equal(WebApiEffect.None, result.Effect);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_write_is_not_reported_as_success_and_has_no_side_effects(bool initiallyEnabled)
    {
        using var ctx = new WebApiTestContext();
        ctx.Server.Enabled = initiallyEnabled;
        Assert.True(ctx.Store.Save(ctx.Options));
        var before = JsonSerializer.Serialize(ctx.Options);
        var originalFile = File.ReadAllText(ctx.Paths.UserSettingsPath);
        var notifications = 0;
        ctx.Options.AdapterFilterChanged += () => notifications++;
        var body = JsonSerializer.Serialize(new { threadCount = 17, includeVirtualAdapters = true,
            theme = "Light", language = "EnUS", webServerEnabled = !initiallyEnabled });

        // 阻止创建临时文件，原有设置仍可正常读取；无需改动权限，也不依赖执行账户。
        Directory.CreateDirectory(ctx.Paths.UserSettingsPath + ".tmp");
        var result = await ctx.DispatchAsync("POST", "/api/settings", body);

        Assert.Equal(500, result.Status);
        Assert.Equal("Internal Server Error", WebApiTestContext.JsonOf(result.Payload).GetProperty("error").GetString());
        Assert.Equal(before, JsonSerializer.Serialize(ctx.Options));
        Assert.Equal(originalFile, File.ReadAllText(ctx.Paths.UserSettingsPath));
        Assert.Equal(0, notifications);
        Assert.Empty(ctx.Host.AppearanceCalls);
        Assert.Equal(0, ctx.Server.EnableCalls);
        Assert.Equal(WebApiEffect.None, result.Effect);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Ui_unavailable_restores_the_original_file_and_does_not_publish(bool appearanceOk, bool existingFile)
    {
        using var ctx = new WebApiTestContext();
        const string original = """{ "Keep": true, "SpeedTest": { "ThreadCount": 41, "Future": 3 } }""";
        if (existingFile) File.WriteAllText(ctx.Paths.UserSettingsPath, original);
        var before = JsonSerializer.Serialize(ctx.Options);
        var oldTheme = ThemeService.Current;
        var oldLanguage = LocalizationService.Current;
        var notifications = 0;
        ctx.Options.AdapterFilterChanged += () => notifications++;
        ctx.Host.AppearanceResult = appearanceOk;
        if (!appearanceOk)
        {
            // 模拟主题已部分改变但语言应用失败；回滚调用应仍被发出并成功恢复。
            ctx.Host.AppearanceResults.Enqueue(false);
            ctx.Host.AppearanceResults.Enqueue(true);
        }
        ctx.Server.EnableResult = false;

        var result = await ctx.DispatchAsync("POST", "/api/settings",
            """{"threadCount":17,"includeVirtualAdapters":true,"theme":"Light","language":"EnUS","webServerEnabled":true}""");

        Assert.Equal(503, result.Status);
        Assert.Equal("UI unavailable", WebApiTestContext.JsonOf(result.Payload).GetProperty("error").GetString());
        Assert.Equal(before, JsonSerializer.Serialize(ctx.Options));
        if (existingFile) Assert.Equal(original, File.ReadAllText(ctx.Paths.UserSettingsPath));
        else Assert.False(File.Exists(ctx.Paths.UserSettingsPath));
        Assert.Equal(0, notifications);
        Assert.Equal(appearanceOk ? 1 : 0, ctx.Server.EnableCalls);
        Assert.Equal(2, ctx.Host.AppearanceCalls.Count);
        Assert.Equal(oldTheme, ctx.Host.AppearanceCalls[^1].Theme);
        Assert.Equal(oldLanguage, ctx.Host.AppearanceCalls[^1].Language);
        Assert.Equal(WebApiEffect.None, result.Effect);
    }

    [Fact]
    public async Task Successful_save_notifies_once_with_complete_persisted_values_and_preserves_omitted_fields()
    {
        using var ctx = new WebApiTestContext();
        ctx.Options.CompensationExtraThreads = 23;
        ctx.Options.AdaptiveStartThreads = 6;
        var notifications = 0;
        string? published = null;
        string? persisted = null;
        ctx.Options.AdapterFilterChanged += () =>
        {
            notifications++;
            published = JsonSerializer.Serialize(ctx.Options);
            using var doc = JsonDocument.Parse(File.ReadAllText(ctx.Paths.UserSettingsPath));
            persisted = JsonSerializer.Serialize(doc.RootElement.GetProperty("SpeedTest").Deserialize<SpeedTestOptions>());
        };

        const string body = """{"threadCount":17,"testTimeoutSec":10000,"averageDelaySec":29,"includeVirtualAdapters":true}""";
        var result = await ctx.DispatchAsync("POST", "/api/settings", body);

        Assert.Equal(200, result.Status);
        Assert.Equal(17, ctx.Options.ThreadCount);
        Assert.Equal(SpeedOptionLimits.TestTimeoutSecMax, ctx.Options.TestTimeoutSec);
        Assert.Equal(29, ctx.Options.AverageDelaySec);
        Assert.True(ctx.Options.IncludeVirtualAdapters);
        Assert.Equal(23, ctx.Options.CompensationExtraThreads);
        Assert.Equal(6, ctx.Options.AdaptiveStartThreads);
        Assert.Equal(JsonSerializer.Serialize(ctx.Options), published);
        Assert.Equal(published, persisted);
        Assert.Equal(200, (await ctx.DispatchAsync("POST", "/api/settings", body)).Status);
        Assert.Equal(1, notifications);
    }
}
