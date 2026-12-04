using System;
using System.IO;
using System.Security;
using System.Threading;

namespace NetSpeedTest.Tests.Support;

/// <summary>
/// 测试临时目录工厂。优先用系统 %TEMP%；宿主不允许写 %TEMP%（受限沙箱、只读容器）时，
/// 降级到测试程序集目录下的 <c>test-tmp</c>，保证测试在任何环境都能跑。
/// </summary>
public static class TestPaths
{
    private const string FallbackRootName = "test-tmp";

    /// <summary>
    /// 建一个可写的一次性目录，返回的对象在 <see cref="TempDirectory.Dispose"/> 时真正删除。
    /// </summary>
    /// <exception cref="IOException">两个候选位置都不可写。</exception>
    public static TempDirectory CreateTempDirectory(string prefix = "nst-test-")
    {
        var name = prefix + Guid.NewGuid().ToString("N");

        var systemTemp = TryGetSystemTempPath();
        if (systemTemp is not null)
        {
            var candidate = Path.Combine(systemTemp, name);
            if (TryCreateWritableDirectory(candidate)) return new TempDirectory(candidate);
        }

        var fallback = Path.Combine(AppContext.BaseDirectory, FallbackRootName, name);
        if (TryCreateWritableDirectory(fallback)) return new TempDirectory(fallback);

        throw new IOException(
            $"测试临时目录不可用：%TEMP%={systemTemp ?? "<unavailable>"}，回落目录={Path.Combine(AppContext.BaseDirectory, FallbackRootName)}");
    }

    private static string? TryGetSystemTempPath()
    {
        try
        {
            var path = Path.GetTempPath();
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        catch (Exception ex) when (IsPathFailure(ex))
        {
            return null;
        }
    }

    /// <summary>真正建目录并写一个探针文件，确认可写，而不是只判断目录存在。</summary>
    private static bool TryCreateWritableDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, ".write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (IsPathFailure(ex))
        {
            TryDeleteDirectory(path);
            return false;
        }
    }

    private static bool IsPathFailure(Exception ex)
        => ex is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or SecurityException;

    internal static bool TryDeleteDirectory(string path, int attempts = 6)
    {
        // 目录里的 SQLite 文件可能被连接池短暂占住，给几次退避重试。
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                if (!Directory.Exists(path)) return true;
                Directory.Delete(path, recursive: true);
                return true;
            }
            catch
            {
                if (attempt < attempts - 1) Thread.Sleep(50 * (attempt + 1));
            }
        }

        return !Directory.Exists(path);
    }

    /// <summary>清理后若降级根目录已空，一并删掉，避免在输出目录留下空壳。</summary>
    internal static void TryRemoveEmptyFallbackRoot()
    {
        try
        {
            var root = Path.Combine(AppContext.BaseDirectory, FallbackRootName);
            if (Directory.Exists(root) && Directory.GetFileSystemEntries(root).Length == 0) Directory.Delete(root);
        }
        catch
        {
            // 其他测试类可能正在同一根目录下建目录，忽略。
        }
    }
}

/// <summary>一次性测试目录，<see cref="Dispose"/> 真正删除；删不掉就抛错，不留下垃圾。</summary>
public sealed class TempDirectory : IDisposable
{
    private int _disposed;

    internal TempDirectory(string path) => Path = path;

    /// <summary>目录绝对路径。</summary>
    public string Path { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (!TestPaths.TryDeleteDirectory(Path))
            throw new IOException($"测试临时目录未能清理干净：{Path}");

        TestPaths.TryRemoveEmptyFallbackRoot();
    }
}
