using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
/// P1-4 回归：用户设置只能有一个写入器（<see cref="SettingsStore"/>）。
/// 这组用例钉住四件事：18 个已知字段全部落盘且可回读、未知段/未知键不丢、
/// 原子写不留临时文件、损坏文件先备份再重建。
/// </summary>
public sealed class SettingsStoreTests : IDisposable
{
    /// <summary>SpeedTest 节的完整字段集（与 SettingsStore 的写入清单一一对应）。</summary>
    private static readonly string[] ExpectedFields =
    {
        "ThreadCount",
        "TestTimeoutSec",
        "AverageDelaySec",
        "RateWindowSec",
        "NicPollIntervalMs",
        "ThreadRampUpMs",
        "LatencyPollIntervalMs",
        "JitterTargetHost",
        "JitterPollIntervalMs",
        "PacketLossTargetHost",
        "PacketLossPollIntervalMs",
        "CompensationEnabled",
        "CompensationThreshold",
        "CompensationExtraThreads",
        "CompensationConfirmSec",
        "AdaptiveThreadsEnabled",
        "AdaptiveStartThreads",
        "IncludeVirtualAdapters"
    };

    private readonly TempDirectory _tempDir;
    private readonly AppPaths _paths;
    private readonly SettingsStore _store;

    public SettingsStoreTests()
    {
        _tempDir = TestPaths.CreateTempDirectory("nst-store-");
        _paths = new AppPaths(_tempDir.Path);
        _store = new SettingsStore(_paths);
    }

    public void Dispose() => _tempDir.Dispose();

    private static SpeedTestOptions NewOptions() => new()
    {
        ThreadCount = 96,
        TestTimeoutSec = 45,
        AverageDelaySec = 7,
        RateWindowSec = 2.5,
        NicPollIntervalMs = 400,
        ThreadRampUpMs = 120,
        LatencyPollIntervalMs = 1500,
        JitterTargetHost = "9.9.9.9",
        JitterPollIntervalMs = 800,
        PacketLossTargetHost = "1.0.0.1",
        PacketLossPollIntervalMs = 900,
        CompensationEnabled = false,
        CompensationThreshold = 0.7,
        CompensationExtraThreads = 24,
        CompensationConfirmSec = 6,
        AdaptiveThreadsEnabled = false,
        AdaptiveStartThreads = 7,
        IncludeVirtualAdapters = true
    };

    private JsonObject ReadRoot()
        => JsonNode.Parse(File.ReadAllText(_paths.UserSettingsPath))!.AsObject();

    [Fact]
    public void Save_writes_all_18_documented_fields()
    {
        var options = NewOptions();

        Assert.True(_store.Save(options));

        var speed = ReadRoot()["SpeedTest"]!.AsObject();
        Assert.Equal(18, speed.Count);
        Assert.Equal(ExpectedFields.OrderBy(x => x, StringComparer.Ordinal),
                     speed.Select(p => p.Key).OrderBy(x => x, StringComparer.Ordinal));

        Assert.Equal(options.ThreadCount, (int)speed["ThreadCount"]!);
        Assert.Equal(options.TestTimeoutSec, (int)speed["TestTimeoutSec"]!);
        Assert.Equal(options.AverageDelaySec, (int)speed["AverageDelaySec"]!);
        Assert.Equal(options.RateWindowSec, (double)speed["RateWindowSec"]!);
        Assert.Equal(options.NicPollIntervalMs, (int)speed["NicPollIntervalMs"]!);
        Assert.Equal(options.ThreadRampUpMs, (int)speed["ThreadRampUpMs"]!);
        Assert.Equal(options.LatencyPollIntervalMs, (int)speed["LatencyPollIntervalMs"]!);
        Assert.Equal(options.JitterTargetHost, (string)speed["JitterTargetHost"]!);
        Assert.Equal(options.JitterPollIntervalMs, (int)speed["JitterPollIntervalMs"]!);
        Assert.Equal(options.PacketLossTargetHost, (string)speed["PacketLossTargetHost"]!);
        Assert.Equal(options.PacketLossPollIntervalMs, (int)speed["PacketLossPollIntervalMs"]!);
        Assert.Equal(options.CompensationEnabled, (bool)speed["CompensationEnabled"]!);
        Assert.Equal(options.CompensationThreshold, (double)speed["CompensationThreshold"]!);
        Assert.Equal(options.CompensationExtraThreads, (int)speed["CompensationExtraThreads"]!);
        Assert.Equal(options.CompensationConfirmSec, (int)speed["CompensationConfirmSec"]!);
        Assert.Equal(options.AdaptiveThreadsEnabled, (bool)speed["AdaptiveThreadsEnabled"]!);
        Assert.Equal(options.AdaptiveStartThreads, (int)speed["AdaptiveStartThreads"]!);
        Assert.Equal(options.IncludeVirtualAdapters, (bool)speed["IncludeVirtualAdapters"]!);
        Assert.Equal(_paths.UserSettingsPath, _store.SettingsPath);
    }

    [Fact]
    public void Save_preserves_unknown_top_level_sections()
    {
        File.WriteAllText(_paths.UserSettingsPath, """
        {
          "Logging": { "LogLevel": { "Default": "Warning" } },
          "SomeOtherSection": { "Keep": "me" },
          "SpeedTest": { "ThreadCount": 4 }
        }
        """);

        Assert.True(_store.Save(NewOptions()));

        var root = ReadRoot();
        Assert.Equal("me", (string)root["SomeOtherSection"]!["Keep"]!);
        Assert.Equal("Warning", (string)root["Logging"]!["LogLevel"]!["Default"]!);
        Assert.Equal(96, (int)root["SpeedTest"]!["ThreadCount"]!);
    }

    [Fact]
    public void Save_preserves_unknown_keys_inside_speed_test()
    {
        File.WriteAllText(_paths.UserSettingsPath, """
        { "SpeedTest": { "FutureOption": "keep-me", "ThreadCount": 1 } }
        """);

        Assert.True(_store.Save(NewOptions()));

        var speed = ReadRoot()["SpeedTest"]!.AsObject();
        Assert.Equal("keep-me", (string)speed["FutureOption"]!);
        Assert.Equal(96, (int)speed["ThreadCount"]!);
        Assert.Equal(19, speed.Count);
    }

    [Fact]
    public void Save_creates_missing_directory_and_file()
    {
        var nested = new AppPaths(Path.Combine(_tempDir.Path, "a", "b", "c"));
        var store = new SettingsStore(nested);

        Assert.True(store.Save(NewOptions()));

        Assert.True(File.Exists(nested.UserSettingsPath));
        Assert.True(File.Exists(Path.Combine(nested.RootDirectory, "appsettings.json")));
    }

    [Fact]
    public void Save_writes_indented_utf8_without_bom()
    {
        Assert.True(_store.Save(NewOptions()));

        var bytes = File.ReadAllBytes(_paths.UserSettingsPath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
            "appsettings.json 不应带 BOM");

        var text = File.ReadAllText(_paths.UserSettingsPath);
        Assert.Contains("\n", text, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(text);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
    }

    [Fact]
    public void Save_backs_up_corrupt_file_and_rebuilds()
    {
        File.WriteAllText(_paths.UserSettingsPath, "{ \"SpeedTest\": { \"ThreadCount\": ");

        Assert.True(_store.Save(NewOptions()));

        var backups = Directory.GetFiles(_paths.RootDirectory, "appsettings.json.corrupt-*");
        Assert.Single(backups);
        Assert.Equal(96, (int)ReadRoot()["SpeedTest"]!["ThreadCount"]!);
    }

    [Fact]
    public void Save_leaves_no_temp_file()
    {
        Assert.True(_store.Save(NewOptions()));
        Assert.True(_store.Save(NewOptions()));

        Assert.Empty(Directory.GetFiles(_paths.RootDirectory, "*.tmp"));
        Assert.Single(Directory.GetFiles(_paths.RootDirectory, "appsettings.json"));
    }

    [Fact]
    public async Task Save_is_thread_safe_and_never_exposes_partial_json()
    {
        var failures = new List<string>();
        using var stop = new CancellationTokenSource();

        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                string? text;
                try
                {
                    text = AtomicJsonFile.ReadAllTextWithRetry(_paths.UserSettingsPath, attempts: 8);
                }
                catch (IOException)
                {
                    continue; // 替换瞬时共享冲突属于环境抖动
                }

                if (string.IsNullOrWhiteSpace(text)) continue;
                try
                {
                    JsonNode.Parse(text);
                }
                catch (JsonException ex)
                {
                    lock (failures) failures.Add(ex.Message);
                }

                Thread.Sleep(1); // 正常读者不会死循环独占文件，这里让出窗口避免人为饿死写入方
            }
        });

        var writers = Enumerable.Range(0, 2).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                var options = NewOptions();
                options.ThreadCount = 2 + ((worker * 40 + i) % 100);
                Assert.True(_store.Save(options));
            }
        })).ToArray();

        await Task.WhenAll(writers);
        stop.Cancel();
        await reader;

        Assert.Empty(failures);
        Assert.Equal(18, ReadRoot()["SpeedTest"]!.AsObject().Count);
    }
}
