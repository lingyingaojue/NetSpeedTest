using System;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using NetSpeedTest.Models;
using NetSpeedTest.Services;

namespace NetSpeedTest.Storage;

/// <summary>用户 <c>appsettings.json</c> 的启动前体检结果。</summary>
public enum AppSettingsStatus
{
    /// <summary>文件不存在，按内嵌默认值运行。</summary>
    Missing,

    /// <summary>文件存在且是一个合法 JSON 对象，可以叠加到内嵌默认值之上。</summary>
    Ok,

    /// <summary>文件损坏：已改名备份，本次只用内嵌默认值运行。</summary>
    Corrupt
}

/// <summary>
/// 启动前校验用户设置覆盖层。旧实现把损坏的 <c>appsettings.json</c> 直接交给
/// <c>ConfigurationBuilder</c>，解析异常会让整个进程在启动阶段崩掉（P1-4）。
/// 这里在构建配置之前把损坏文件挪走，让应用退回内嵌默认值继续启动，绝不抛异常。
/// </summary>
public static class AppSettingsLoader
{
    // 一个损坏的覆盖字段不能中断启动或使其它有效字段丢失。仅在内存中恢复。
    internal static SpeedTestOptions ReadSpeedOptions(IConfiguration configuration)
    {
        var section = configuration.GetSection("SpeedTest");
        var options = new SpeedTestOptions();
        foreach (var key in SettingsStore.SpeedTestFields)
        {
            var property = typeof(SpeedTestOptions).GetProperty(key)!;
            try
            {
                var value = section.GetValue(property.PropertyType, key);
                if (value == null || value is double d && !double.IsFinite(d)) continue;
                property.SetValue(options, value);
            }
            catch (InvalidOperationException)
            {
                Logger.Log($"Invalid SpeedTest:{key}, using the default value.");
            }
        }
        SpeedSettingsPolicy.Clamp(options);
        options.AverageDelaySec = Math.Min(options.AverageDelaySec, options.TestTimeoutSec);
        return options;
    }

    /// <summary>检查用户设置文件，必要时备份损坏文件。</summary>
    public static AppSettingsStatus Prepare(string userSettingsPath) => Prepare(userSettingsPath, out _);

    /// <summary>检查用户设置文件，必要时备份损坏文件并返回备份路径。</summary>
    public static AppSettingsStatus Prepare(string userSettingsPath, out string? backupPath)
    {
        backupPath = null;
        if (string.IsNullOrWhiteSpace(userSettingsPath)) return AppSettingsStatus.Missing;

        try
        {
            if (!File.Exists(userSettingsPath)) return AppSettingsStatus.Missing;

            string? text;
            try
            {
                text = AtomicJsonFile.ReadAllTextWithRetry(userSettingsPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 读不动就别动它：当成「没有可用覆盖层」，文件留给用户/下一轮修复。
                Logger.Log($"User settings unreadable, falling back to embedded defaults: {ex.Message}");
                return AppSettingsStatus.Missing;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                Logger.Log("User settings is empty, treated as corrupt and backed up.");
                AtomicJsonFile.BackupCorrupt(userSettingsPath, out backupPath);
                return AppSettingsStatus.Corrupt;
            }

            try
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object) return AppSettingsStatus.Ok;

                Logger.Log($"User settings root is {doc.RootElement.ValueKind}, expected an object; backing up.");
                AtomicJsonFile.BackupCorrupt(userSettingsPath, out backupPath);
                return AppSettingsStatus.Corrupt;
            }
            catch (JsonException ex)
            {
                Logger.Log($"User settings is not valid JSON ({ex.Message}); backing up and using embedded defaults.");
                AtomicJsonFile.BackupCorrupt(userSettingsPath, out backupPath);
                return AppSettingsStatus.Corrupt;
            }
        }
        catch (Exception ex)
        {
            // 体检本身不允许阻断启动。
            Logger.Log($"Prepare user settings failed: {ex.Message}");
            return AppSettingsStatus.Missing;
        }
    }
}
