using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using NetSpeedTest.Services;

namespace NetSpeedTest.Services.Web;

/// <summary>静态资源的来源。</summary>
public enum StaticAssetSource
{
    /// <summary>没有找到。</summary>
    None,

    /// <summary>来自用户覆盖目录（<c>%LOCALAPPDATA%\NetSpeedTest\wwwroot</c>）。</summary>
    Override,

    /// <summary>来自内嵌进程序集的随包资源（升级后立即生效）。</summary>
    Embedded
}

/// <summary>
/// 网页静态资源解析（P2-2/P2-3）：只有两级——
/// 用户覆盖目录 → 内嵌资源。exe 同级 <c>wwwroot</c> 那一层已删除（评审 M9）：
/// 它会把旧文件永久压在新版本内嵌资源之上，导致「升级后网页不生效」。
/// 本类只负责「把相对路径变成一个字节数组」，令牌/版本注入仍由 WebServerService 负责。
/// </summary>
public static class StaticAssetResolver
{
    /// <summary>随包资源前缀：项目根 <c>wwwroot/**</c> 被 csproj 以 EmbeddedResource 打入程序集。</summary>
    private const string EmbeddedPrefix = "NetSpeedTest.wwwroot.";

    /// <summary>
    /// 解析一个相对路径：先用户覆盖目录，再内嵌资源。
    /// 路径不合法（绝对路径、根路径、含 <c>..</c>、空段）时直接返回 false，不做任何文件访问。
    /// </summary>
    public static bool TryResolve(string? overrideRoot, string? relativePath, out byte[]? bytes, out StaticAssetSource source)
    {
        bytes = null;
        source = StaticAssetSource.None;

        if (!TryNormalize(relativePath, out var normalized)) return false;

        if (TryReadOverride(overrideRoot, normalized, out bytes))
        {
            source = StaticAssetSource.Override;
            return true;
        }

        if (TryReadEmbedded(normalized, out bytes))
        {
            source = StaticAssetSource.Embedded;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 归一化请求路径：统一成 <c>assets/web.js</c> 形式。
    /// 拒绝根路径、绝对路径（含盘符/UNC）、点段与 <c>..</c> 穿越。
    /// </summary>
    internal static bool TryNormalize(string? relativePath, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)) return false;

        var path = relativePath.Trim().Replace('\\', '/');
        if (path.Length == 0) return false;
        if (path[0] == '/') return false;              // "/index.html" 是 URL 根路径，不是相对路径
        if (path.Contains(':')) return false;          // 盘符、备用数据流、URL scheme
        if (Path.IsPathRooted(path)) return false;     // 本地绝对路径

        var segments = new List<string>(4);
        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0) return false;     // 空段（a//b、末尾斜杠）
            if (segment == ".") return false;          // 点段
            if (segment == "..") return false;         // 目录穿越
            segments.Add(segment);
        }

        if (segments.Count == 0) return false;

        normalized = string.Join('/', segments);
        return true;
    }

    /// <summary>从用户覆盖目录读取；解析后路径必须仍在该目录内（二次防线）。</summary>
    private static bool TryReadOverride(string? overrideRoot, string normalized, out byte[]? bytes)
    {
        bytes = null;
        if (string.IsNullOrWhiteSpace(overrideRoot)) return false;

        try
        {
            var rootFull = Path.GetFullPath(overrideRoot);
            var candidate = Path.GetFullPath(Path.Combine(rootFull, normalized.Replace('/', Path.DirectorySeparatorChar)));

            // 带分隔符比较，避免 "wwwroot-evil" 这类同前缀兄弟目录混进来。
            if (!candidate.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!File.Exists(candidate)) return false;

            bytes = File.ReadAllBytes(candidate);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException or SecurityException)
        {
            Logger.Log($"Static override read failed ({normalized}): {ex.Message}");
            return false;
        }
    }

    /// <summary>从程序集内嵌资源读取（<c>wwwroot/index.html</c> → <c>NetSpeedTest.wwwroot.index.html</c>）。</summary>
    private static bool TryReadEmbedded(string normalized, out byte[]? bytes)
    {
        bytes = null;
        try
        {
            var resourceName = EmbeddedPrefix + normalized.Replace('/', '.');
            using var stream = typeof(StaticAssetResolver).Assembly.GetManifestResourceStream(resourceName);
            if (stream == null) return false;

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Log($"Embedded asset read failed ({normalized}): {ex.Message}");
            return false;
        }
    }
}
