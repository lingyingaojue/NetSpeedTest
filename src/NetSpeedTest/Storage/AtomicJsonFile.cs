using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace NetSpeedTest.Storage;

/// <summary>
/// 配置文件的底层读写：带去抖重试的读取、原子写入、损坏文件备份（F-10）。
/// 这里是全仓库唯一实现「写配置文件」的地方，服务层只负责组装内容。
/// </summary>
public static class AtomicJsonFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// 读取文本文件；文件不存在返回 null。文件正在被原子替换时会短暂共享冲突，
    /// 用退避重试跨过去，避免把用户的设置静默丢弃。
    /// </summary>
    public static string? ReadAllTextWithRetry(string path, int attempts = 4)
    {
        var maxAttempts = Math.Max(1, attempts);
        for (var attempt = 0; ; attempt++)
        {
            if (!File.Exists(path)) return null;
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < maxAttempts - 1)
            {
                Thread.Sleep(25 * (attempt + 1));
            }
        }
    }

    /// <summary>
    /// 原子写入：同目录临时文件 + <see cref="File.Move(string, string, bool)"/> 覆盖替换。
    /// 进程中断时目标文件要么是旧内容、要么是新内容，不会出现半截 JSON；失败时清理临时文件。
    /// 替换瞬间可能有读者正打开着目标文件（读共享会短暂拒绝删除），因此按退避重试，
    /// 不能因为一次瞬时共享冲突就把用户的设置丢掉。
    /// </summary>
    public static void WriteAllTextAtomic(string path, string content, int attempts = 5)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var maxAttempts = Math.Max(1, attempts);
        for (var attempt = 0; ; attempt++)
        {
            string? tempPath = path + ".tmp";
            try
            {
                File.WriteAllText(tempPath, content, Utf8NoBom);
                File.Move(tempPath, path, overwrite: true);
                tempPath = null;
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < maxAttempts - 1)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
            finally
            {
                if (tempPath != null)
                {
                    try { File.Delete(tempPath); } catch { /* 清理尽力而为，不掩盖原始异常 */ }
                }
            }
        }
    }

    /// <summary>
    /// 把损坏的文件改名备份为 <c>&lt;name&gt;.corrupt-yyyyMMdd-HHmmss</c>（同秒冲突时追加序号）。
    /// 返回是否真的备份了文件；<paramref name="backupPath"/> 为备份文件绝对路径。
    /// </summary>
    public static bool BackupCorrupt(string path, out string? backupPath)
    {
        backupPath = null;
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory)) directory = Directory.GetCurrentDirectory();

            var fileName = Path.GetFileName(path);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var candidate = Path.Combine(directory, $"{fileName}.corrupt-{stamp}");

            for (var suffix = 1; File.Exists(candidate); suffix++)
                candidate = Path.Combine(directory, $"{fileName}.corrupt-{stamp}-{suffix}");

            File.Move(path, candidate);
            backupPath = candidate;
            return true;
        }
        catch
        {
            // 备份失败时保持原文件不动：丢一份坏配置也好过丢用户数据。
            return false;
        }
    }
}
