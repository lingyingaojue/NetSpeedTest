using System;
using System.IO;
using System.Security;

namespace NetSpeedTest.Services;

public static class Logger
{
    private static volatile bool _enabled;
    private static readonly LogFile DebugLog = new("debug.log", () => AppContext.BaseDirectory, LocalLogs, TempLogs);
    internal static readonly LogFile Startup = new("startup.log", LocalLogs, TempLogs, () => AppContext.BaseDirectory);

    public static bool Enabled
    {
        get => _enabled;
        set => _enabled = value;
    }

    public static void Log(string msg)
    {
        if (_enabled) DebugLog.Write(msg);
    }

    internal static void Fatal(string msg) => DebugLog.Write(msg);

    private static string LocalLogs() => LogsUnder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    private static string TempLogs() => LogsUnder(Path.GetTempPath());
    private static string LogsUnder(string root) => Path.IsPathFullyQualified(root)
        ? Path.Combine(root, "NetSpeedTest", "logs") : string.Empty;
}

/// <summary>每个候选位置单独解析并实际追加；只报告成功写入的路径，绝不依赖当前工作目录。</summary>
internal sealed class LogFile(string name, params Func<string>[] directories)
{
    private readonly object _gate = new();

    internal string? Write(string message)
    {
        lock (_gate)
        {
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
            foreach (var resolve in directories)
            {
                try
                {
                    var root = resolve();
                    if (!Path.IsPathFullyQualified(root)) continue;
                    Directory.CreateDirectory(root);
                    var path = Path.Combine(root, name);
                    File.AppendAllText(path, line);
                    return path;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException)
                {
                    // 继续尝试下一个用户可写位置；日志失败不能掩盖启动原始错误。
                }
            }

            System.Diagnostics.Debug.WriteLine($"Logger write failed: {message}");
            return null;
        }
    }
}
