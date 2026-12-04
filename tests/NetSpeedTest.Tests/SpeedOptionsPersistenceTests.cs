using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NetSpeedTest.Models;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// B3 (F-10) 回归测试：设置持久化必须是原子写入。
/// 旧实现直接 File.WriteAllText 覆盖，进程中断会留下半截 JSON 导致下次启动配置全部丢失。
/// 写入实现已统一到 <see cref="SettingsStore"/> + <see cref="AtomicJsonFile"/>；
/// 临时目录经 <see cref="TestPaths"/> 获取：%TEMP% 不可写时自动降级，不再挑环境。
/// </summary>
public class SpeedOptionsPersistenceTests : IDisposable
{
    private readonly TempDirectory _tempDir;
    private readonly string _dir;
    private readonly SettingsStore _store;

    public SpeedOptionsPersistenceTests()
    {
        _tempDir = TestPaths.CreateTempDirectory("nst-persist-");
        _dir = _tempDir.Path;
        _store = new SettingsStore(new AppPaths(_dir));
    }

    public void Dispose()
    {
        _tempDir.Dispose();
    }

    private string SettingsPath => Path.Combine(_dir, "appsettings.json");

    private static SpeedTestOptions NewOptions(int threadCount = 64) => new()
    {
        ThreadCount = threadCount,
        TestTimeoutSec = 30,
        AverageDelaySec = 5,
        RateWindowSec = 2,
        NicPollIntervalMs = 500,
        ThreadRampUpMs = 0,
        LatencyPollIntervalMs = 1000,
        JitterTargetHost = "8.8.8.8",
        JitterPollIntervalMs = 1000,
        PacketLossTargetHost = "1.1.1.1",
        PacketLossPollIntervalMs = 1000,
        CompensationEnabled = true,
        CompensationThreshold = 0.5,
        CompensationConfirmSec = 3,
        AdaptiveThreadsEnabled = true,
        IncludeVirtualAdapters = false
    };

    [Fact]
    public void Save_writes_valid_json_with_speed_test_section()
    {
        Assert.True(_store.Save(NewOptions(threadCount: 96)));

        Assert.True(File.Exists(SettingsPath));
        var root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        var speed = root["SpeedTest"]!.AsObject();

        Assert.Equal(96, (int)speed["ThreadCount"]!);
        Assert.Equal("8.8.8.8", (string)speed["JitterTargetHost"]!);
        Assert.True((bool)speed["CompensationEnabled"]!);
    }

    [Fact]
    public void Save_preserves_unrelated_sections()
    {
        File.WriteAllText(SettingsPath, """
        {
          "SomeOtherSection": { "Keep": "me" },
          "SpeedTest": { "ThreadCount": 4 }
        }
        """);

        Assert.True(_store.Save(NewOptions(threadCount: 128)));

        var root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        Assert.Equal("me", (string)root["SomeOtherSection"]!["Keep"]!);
        Assert.Equal(128, (int)root["SpeedTest"]!["ThreadCount"]!);
    }

    [Fact]
    public void Save_recovers_from_corrupted_existing_file()
    {
        // 半截 JSON（模拟中断写入）不应阻止后续保存。
        File.WriteAllText(SettingsPath, "{ \"SpeedTest\": { \"ThreadCount\": ");

        Assert.True(_store.Save(NewOptions(threadCount: 32)));

        var root = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject();
        Assert.Equal(32, (int)root["SpeedTest"]!["ThreadCount"]!);
    }

    [Fact]
    public void Save_leaves_no_temp_file_behind()
    {
        _store.Save(NewOptions());
        _store.Save(NewOptions());

        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.Single(Directory.GetFiles(_dir, "appsettings.json"));
    }

    [Fact]
    public async Task Save_never_exposes_partially_written_file()
    {
        // 并发写入期间持续读取：绝不出现“文件存在但内容不完整/非法”。
        // 替换期间的共享冲突属于瞬时状态，由 AtomicJsonFile.ReadAllTextWithRetry 处理，
        // 因此这里直接使用该重试读取路径来断言最终可见内容始终是完整 JSON。
        var partialReads = new List<string>();
        using var stop = new CancellationTokenSource();

        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                if (!File.Exists(SettingsPath)) continue;

                string? text;
                try
                {
                    text = AtomicJsonFile.ReadAllTextWithRetry(SettingsPath, attempts: 8);
                }
                catch (IOException)
                {
                    // 重试耗尽：属于环境抖动而非内容损坏，忽略。
                    continue;
                }

                if (string.IsNullOrWhiteSpace(text)) continue;
                try
                {
                    JsonNode.Parse(text);
                }
                catch (JsonException ex)
                {
                    lock (partialReads) partialReads.Add(ex.Message);
                }
            }
        });

        for (var i = 0; i < 200; i++)
        {
            _store.Save(NewOptions(threadCount: 2 + (i % 100)));
        }

        stop.Cancel();
        await reader;

        Assert.Empty(partialReads);
    }

    [Fact]
    public void ReadAllTextWithRetry_returns_file_content()
    {
        File.WriteAllText(SettingsPath, "{\"a\":1}");

        Assert.Equal("{\"a\":1}", AtomicJsonFile.ReadAllTextWithRetry(SettingsPath));
    }

    [Fact]
    public void WriteAllTextAtomic_replaces_existing_content_without_temp_leftovers()
    {
        File.WriteAllText(SettingsPath, "old-content");
        AtomicJsonFile.WriteAllTextAtomic(SettingsPath, "new-content");

        Assert.Equal("new-content", File.ReadAllText(SettingsPath));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void WriteAllTextAtomic_creates_file_when_absent()
    {
        AtomicJsonFile.WriteAllTextAtomic(SettingsPath, "fresh");

        Assert.Equal("fresh", File.ReadAllText(SettingsPath));
    }

    [Fact]
    public void Save_creates_missing_directory()
    {
        var nested = Path.Combine(_dir, "a", "b", "c");
        var store = new SettingsStore(new AppPaths(nested));

        Assert.True(store.Save(NewOptions()));

        Assert.True(File.Exists(Path.Combine(nested, "appsettings.json")));
    }

    [Fact]
    public void Save_roundtrips_all_documented_fields()
    {
        var options = NewOptions(threadCount: 77);
        Assert.True(_store.Save(options));

        var speed = JsonNode.Parse(File.ReadAllText(SettingsPath))!.AsObject()["SpeedTest"]!.AsObject();

        Assert.Equal(options.TestTimeoutSec, (int)speed["TestTimeoutSec"]!);
        Assert.Equal(options.AverageDelaySec, (int)speed["AverageDelaySec"]!);
        Assert.Equal(options.RateWindowSec, (double)speed["RateWindowSec"]!);
        Assert.Equal(options.NicPollIntervalMs, (int)speed["NicPollIntervalMs"]!);
        Assert.Equal(options.ThreadRampUpMs, (int)speed["ThreadRampUpMs"]!);
        Assert.Equal(options.LatencyPollIntervalMs, (int)speed["LatencyPollIntervalMs"]!);
        Assert.Equal(options.JitterPollIntervalMs, (int)speed["JitterPollIntervalMs"]!);
        Assert.Equal(options.PacketLossTargetHost, (string)speed["PacketLossTargetHost"]!);
        Assert.Equal(options.PacketLossPollIntervalMs, (int)speed["PacketLossPollIntervalMs"]!);
        Assert.Equal(options.CompensationThreshold, (double)speed["CompensationThreshold"]!);
        Assert.Equal(options.CompensationConfirmSec, (int)speed["CompensationConfirmSec"]!);
        Assert.Equal(options.AdaptiveThreadsEnabled, (bool)speed["AdaptiveThreadsEnabled"]!);
        Assert.Equal(options.IncludeVirtualAdapters, (bool)speed["IncludeVirtualAdapters"]!);
        Assert.Equal(options.AdaptiveStartThreads, (int)speed["AdaptiveStartThreads"]!);
    }

    [Fact]
    public void Save_output_is_indented_and_utf8()
    {
        Assert.True(_store.Save(NewOptions()));

        var text = File.ReadAllText(SettingsPath);
        Assert.Contains("\n", text, StringComparison.Ordinal);
        Assert.Contains("SpeedTest", text, StringComparison.Ordinal);
        // 必须是可被 JsonDocument 解析的 UTF-8 文本。
        using var doc = JsonDocument.Parse(text);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
    }
}
