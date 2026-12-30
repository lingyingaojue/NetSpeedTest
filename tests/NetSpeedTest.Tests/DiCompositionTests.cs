using System.Collections.Generic;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Contracts;
using NetSpeedTest.Services.Factories;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// P1-5 / G 验收补强：用**真实容器**验证 <see cref="App.ConfigureServices"/> 的注册装配。
/// 这里不构造 <see cref="App"/>（它需要 WPF Application、注册表与窗口），
/// 也不解析 <see cref="IAppHost"/> / <see cref="MainViewModel"/>（构造 MainViewModel 会碰 Application.Current），
/// 只靠 <c>ValidateOnBuild</c> 把整张依赖图验一遍，再解析几个与界面无关的服务。
/// </summary>
public sealed class DiCompositionTests : IDisposable
{
    private readonly TempDirectory _tempDir;

    public DiCompositionTests() => _tempDir = TestPaths.CreateTempDirectory("nst-di-");

    public void Dispose()
    {
        // 容器里解析过 DataService/ProfileService，SQLite 连接会回到连接池并占住临时目录里的库文件。
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _tempDir.Dispose();
    }

    private IConfiguration BuildConfiguration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SpeedTest:ThreadCount"] = "64",
            ["SpeedTest:TestTimeoutSec"] = "60",
            ["SpeedTest:AverageDelaySec"] = "10",
            ["SpeedTest:JitterTargetHost"] = "8.8.8.8",
            ["SpeedTest:PacketLossTargetHost"] = "1.1.1.1",
            ["Advertising:SponsorName"] = "test-sponsor",
            ["PresetNodes:0:Name"] = "node-a",
            ["PresetNodes:0:DownloadUrls:0"] = "http://8.8.8.8/"
        })
        .Build();

    [Fact]
    public void Startup_uses_defaults_only_for_bad_fields_and_applies_engine_limits()
    {
        var values = new Dictionary<string, string?>
        {
            ["SpeedTest:ThreadCount"] = "oops",
            ["SpeedTest:TestTimeoutSec"] = "8",
            ["SpeedTest:AverageDelaySec"] = "25",
            ["SpeedTest:RateWindowSec"] = "NaN",
            ["SpeedTest:CompensationThreshold"] = "Infinity",
            ["SpeedTest:LatencyPollIntervalMs"] = "no",
            ["SpeedTest:ThreadRampUpMs"] = "-1",
            ["SpeedTest:AdaptiveThreadsEnabled"] = "maybe",
            ["SpeedTest:AdaptiveStartThreads"] = "3000",
            ["SpeedTest:IncludeVirtualAdapters"] = "true",
            ["SpeedTest:JitterTargetHost"] = "  ",
            ["SpeedTest:PacketLossPollIntervalMs"] = "1500"
        };
        var services = new ServiceCollection();
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        App.ConfigureServices(services, new AppPaths(_tempDir.Path), config);
        using var provider = services.BuildServiceProvider();
        var o = provider.GetRequiredService<SpeedTestOptions>();
        Assert.Equal(128, o.ThreadCount);
        Assert.Equal(10, o.TestTimeoutSec);
        Assert.Equal(10, o.AverageDelaySec);
        Assert.Equal(3, o.RateWindowSec);
        Assert.Equal(0.5, o.CompensationThreshold);
        Assert.Equal(1000, o.LatencyPollIntervalMs);
        Assert.Equal(0, o.ThreadRampUpMs);
        Assert.True(o.AdaptiveThreadsEnabled);
        Assert.Equal(1024, o.AdaptiveStartThreads);
        Assert.True(o.IncludeVirtualAdapters);
        Assert.Equal("8.8.8.8", o.JitterTargetHost);
        Assert.Equal(1500, o.PacketLossPollIntervalMs);
        Assert.Null(SpeedSettingsPolicy.Validate(o));
        Assert.Equal("oops", config["SpeedTest:ThreadCount"]);
    }

    [Fact]
    public void ConfigureServices_registrations_pass_validate_on_build()
    {
        var paths = new AppPaths(_tempDir.Path);
        var configuration = BuildConfiguration();
        var services = new ServiceCollection();

        App.ConfigureServices(services, paths, configuration);

        // ValidateOnBuild 会把每个注册的构造函数依赖都验一遍（不会执行构造函数/工厂）。
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        Assert.NotNull(provider);
    }

    [Fact]
    public void ConfigureServices_exposes_the_core_services_from_the_real_container()
    {
        var paths = new AppPaths(_tempDir.Path);
        var configuration = BuildConfiguration();
        var services = new ServiceCollection();

        App.ConfigureServices(services, paths, configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true
        });

        // 路径与持久化层：必须拿到测试传入的路径，不能落到真实用户目录。
        Assert.Same(paths, provider.GetRequiredService<AppPaths>());
        Assert.NotNull(provider.GetRequiredService<SettingsStore>());
        Assert.NotNull(provider.GetRequiredService<WebSettingsStore>());
        Assert.NotNull(provider.GetRequiredService<DataService>());
        Assert.NotNull(provider.GetRequiredService<ProfileService>());
        Assert.Equal(64, provider.GetRequiredService<SpeedTestOptions>().ThreadCount);

        // 工厂：MainViewModel 靠它们拿引擎与页面。
        Assert.IsType<SpeedTestServiceFactory>(provider.GetRequiredService<ISpeedTestServiceFactory>());
        Assert.IsType<PageFactory>(provider.GetRequiredService<IPageFactory>());

        // IAppHost 由 MainViewModel 实现；构造它需要 WPF Application，所以只断言注册与类型关系。
        Assert.Contains(services, d => d.ServiceType == typeof(IAppHost));
        Assert.Contains(services, d => d.ServiceType == typeof(MainViewModel));
        Assert.True(typeof(IAppHost).IsAssignableFrom(typeof(MainViewModel)));

        // WebServerService 直接以具体类型注册，接口映射通过实现关系体现（未单独 AddSingleton<IWebServerControl>）。
        Assert.Contains(services, d => d.ServiceType == typeof(WebServerService));
        Assert.True(typeof(IWebServerControl).IsAssignableFrom(typeof(WebServerService)));

        // WebApiDispatcher 由 WebServerService 内部创建，这里验证它的依赖都能从容器解析。
        Assert.NotNull(provider.GetRequiredService<SettingsStore>());
        Assert.NotNull(provider.GetRequiredService<ProfileService>());
        Assert.NotNull(provider.GetRequiredService<DataService>());
        Assert.NotNull(provider.GetRequiredService<SpeedTestOptions>());
    }
}
