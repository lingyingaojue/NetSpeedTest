using System.IO;
using NetSpeedTest.Services;

namespace NetSpeedTest.Storage;

internal static class ReportFile
{
    // 临时文件与目标同卷，写入和关闭均成功后才替换原报告。
    internal static void Write(string path, Action<Stream> write)
    {
        var destination = Path.GetFullPath(path);
        var tempPath = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream) write(stream);
            File.Move(tempPath, destination, overwrite: true);
        }
        catch
        {
            try { File.Delete(tempPath); }
            catch (Exception ex) { Logger.Log($"Report cleanup failed: {ex.Message}"); }
            throw;
        }
    }
}
