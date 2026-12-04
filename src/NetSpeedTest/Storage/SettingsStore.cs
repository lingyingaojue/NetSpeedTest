using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetSpeedTest.Models;
using NetSpeedTest.Services;

namespace NetSpeedTest.Storage;

/// <summary>
/// 用户设置 <c>appsettings.json</c> 的唯一写入器（P1-4）。
/// 设置页与 REST 写入都走这里：保留未知顶层段与 SpeedTest 里的未知键，只更新已知的 18 个字段，
/// 原子写、UTF-8 无 BOM、缩进输出；现有文件损坏时先备份再重建，异常一律转成 false 不外抛。
/// </summary>
public sealed class SettingsStore
{
    /// <summary>SpeedTest 节的完整字段集，顺序即落盘顺序。</summary>
    internal static readonly string[] SpeedTestFields =
    {
        nameof(SpeedTestOptions.ThreadCount),
        nameof(SpeedTestOptions.TestTimeoutSec),
        nameof(SpeedTestOptions.AverageDelaySec),
        nameof(SpeedTestOptions.RateWindowSec),
        nameof(SpeedTestOptions.NicPollIntervalMs),
        nameof(SpeedTestOptions.ThreadRampUpMs),
        nameof(SpeedTestOptions.LatencyPollIntervalMs),
        nameof(SpeedTestOptions.JitterTargetHost),
        nameof(SpeedTestOptions.JitterPollIntervalMs),
        nameof(SpeedTestOptions.PacketLossTargetHost),
        nameof(SpeedTestOptions.PacketLossPollIntervalMs),
        nameof(SpeedTestOptions.CompensationEnabled),
        nameof(SpeedTestOptions.CompensationThreshold),
        nameof(SpeedTestOptions.CompensationExtraThreads),
        nameof(SpeedTestOptions.CompensationConfirmSec),
        nameof(SpeedTestOptions.AdaptiveThreadsEnabled),
        nameof(SpeedTestOptions.AdaptiveStartThreads),
        nameof(SpeedTestOptions.IncludeVirtualAdapters)
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly AppPaths _paths;
    private readonly object _gate = new();

    public SettingsStore(AppPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    /// <summary>用户设置文件绝对路径。</summary>
    public string SettingsPath => _paths.UserSettingsPath;

    /// <summary>
    /// 把选项写入用户设置文件。返回 false 表示这次保存失败（已记日志），调用方应提示用户。
    /// </summary>
    public bool Save(SpeedTestOptions options)
    {
        if (options is null) return false;

        lock (_gate)
        {
            try
            {
                _paths.EnsureLocalDataDirectory();
                var path = _paths.UserSettingsPath;
                var root = LoadRoot(path);

                var speed = root["SpeedTest"] as JsonObject ?? new JsonObject();
                speed[nameof(SpeedTestOptions.ThreadCount)] = options.ThreadCount;
                speed[nameof(SpeedTestOptions.TestTimeoutSec)] = options.TestTimeoutSec;
                speed[nameof(SpeedTestOptions.AverageDelaySec)] = options.AverageDelaySec;
                speed[nameof(SpeedTestOptions.RateWindowSec)] = options.RateWindowSec;
                speed[nameof(SpeedTestOptions.NicPollIntervalMs)] = options.NicPollIntervalMs;
                speed[nameof(SpeedTestOptions.ThreadRampUpMs)] = options.ThreadRampUpMs;
                speed[nameof(SpeedTestOptions.LatencyPollIntervalMs)] = options.LatencyPollIntervalMs;
                speed[nameof(SpeedTestOptions.JitterTargetHost)] = options.JitterTargetHost;
                speed[nameof(SpeedTestOptions.JitterPollIntervalMs)] = options.JitterPollIntervalMs;
                speed[nameof(SpeedTestOptions.PacketLossTargetHost)] = options.PacketLossTargetHost;
                speed[nameof(SpeedTestOptions.PacketLossPollIntervalMs)] = options.PacketLossPollIntervalMs;
                speed[nameof(SpeedTestOptions.CompensationEnabled)] = options.CompensationEnabled;
                speed[nameof(SpeedTestOptions.CompensationThreshold)] = options.CompensationThreshold;
                speed[nameof(SpeedTestOptions.CompensationExtraThreads)] = options.CompensationExtraThreads;
                speed[nameof(SpeedTestOptions.CompensationConfirmSec)] = options.CompensationConfirmSec;
                speed[nameof(SpeedTestOptions.AdaptiveThreadsEnabled)] = options.AdaptiveThreadsEnabled;
                speed[nameof(SpeedTestOptions.AdaptiveStartThreads)] = options.AdaptiveStartThreads;
                speed[nameof(SpeedTestOptions.IncludeVirtualAdapters)] = options.IncludeVirtualAdapters;
                root["SpeedTest"] = speed;

                AtomicJsonFile.WriteAllTextAtomic(path, root.ToJsonString(WriteOptions));
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"SettingsStore.Save failed: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>
    /// 读取现有根对象；文件不存在返回空对象。
    /// 内容损坏时先备份再重建（否则用户的设置永远无法恢复），非 JSON 对象的根一律按损坏处理。
    /// </summary>
    private static JsonObject LoadRoot(string path)
    {
        if (!File.Exists(path)) return new JsonObject();

        string? text;
        try
        {
            text = AtomicJsonFile.ReadAllTextWithRetry(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 读不到就别覆盖：宁可这次保存失败，也不能把用户文件写坏。
            throw new IOException($"无法读取现有设置文件 {path}：{ex.Message}", ex);
        }

        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            Logger.Log($"Existing settings is not valid JSON, backing up: {ex.Message}");
            AtomicJsonFile.BackupCorrupt(path, out _);
            return new JsonObject();
        }

        if (node is JsonObject obj) return obj;

        Logger.Log("Existing settings root is not a JSON object, backing up.");
        AtomicJsonFile.BackupCorrupt(path, out _);
        return new JsonObject();
    }
}
