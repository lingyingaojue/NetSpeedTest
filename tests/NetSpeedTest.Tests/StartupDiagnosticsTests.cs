using System.IO;
using NetSpeedTest.Services;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class StartupDiagnosticsTests
{
    [Fact]
    public void Published_entry_is_the_guarded_STA_main()
    {
        var entry = typeof(App).Assembly.EntryPoint;
        Assert.NotNull(entry);
        Assert.Equal(typeof(Program), entry.DeclaringType);
        Assert.True(entry.IsDefined(typeof(STAThreadAttribute), false));
    }

    [Fact]
    public void Successful_run_keeps_exit_code_and_does_not_show_an_error()
    {
        var log = new LogFile("startup.log", () => throw new InvalidOperationException("unexpected log write"));
        string? dialog = null;
        Assert.Equal(7, Program.Run(() => 7, message => dialog = message, log));
        Assert.Null(dialog);
    }

    [Fact]
    public void Log_resolves_only_needed_roots_and_falls_back_if_a_previous_file_is_locked()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var first = Path.Combine(temp.Path, "preferred");
        var second = Path.Combine(temp.Path, "fallback");
        var log = new LogFile("startup.log", () => first, () => second);
        var initial = log.Write("一");
        Assert.Equal(Path.Combine(first, "startup.log"), initial);
        Assert.False(Directory.Exists(second));
        using (File.Open(initial!, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var fallback = log.Write("二");
            Assert.Equal(Path.Combine(second, "startup.log"), fallback);
            Assert.Contains("二", File.ReadAllText(fallback!));
        }
        Assert.Contains("一", File.ReadAllText(initial!));
    }

    [Fact]
    public void Constructor_failure_includes_actual_log_path_and_inner_error()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var log = new LogFile("startup.log", () => "", () => "relative", () => throw new IOException("TEMP"), () => temp.Path);
        var error = new InvalidOperationException("加载界面失败", new IOException("资源无法读取"));
        var dialogs = new List<string>();
        Assert.Equal(1, Program.Run(() => throw error, dialogs.Add, log));
        var dialog = Assert.Single(dialogs);
        var path = Path.Combine(temp.Path, "startup.log");
        Assert.Contains(path, dialog);
        Assert.Contains("加载界面失败", dialog);
        Assert.Contains("资源无法读取", dialog);
        Assert.Contains(error.ToString(), File.ReadAllText(path));
    }

    [Fact]
    public void Broken_portable_marker_is_reported_without_altering_data_even_when_no_log_is_writable()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var marker = Path.Combine(temp.Path, StartupDataDirectory.MarkerFileName);
        File.WriteAllText(marker, "broken");
        var root = Path.Combine(temp.Path, "untouched");
        var options = new StartupDataDirectoryOptions { ProgramDirectory = temp.Path, DefaultRootDirectory = root };
        var log = new LogFile("startup.log", () => marker, () => throw new UnauthorizedAccessException());
        var dialogs = new List<string>();
        var code = Program.Run(() => { StartupDataDirectory.Prepare(options); return 0; }, dialogs.Add, log);
        Assert.Equal(1, code);
        var dialog = Assert.Single(dialogs);
        Assert.Contains(marker, dialog);
        Assert.Contains("无法写入启动日志", dialog);
        Assert.DoesNotContain("诊断日志：", dialog);
        Assert.Equal("broken", File.ReadAllText(marker));
        Assert.False(Directory.Exists(root));
        Assert.False(Directory.Exists(Path.Combine(temp.Path, "data")));
    }

    [Fact]
    public void Dialog_failure_does_not_mask_the_original_error_or_change_the_exit_code()
    {
        using var temp = TestPaths.CreateTempDirectory();
        var log = new LogFile("startup.log", () => temp.Path);
        Assert.Equal(1, Program.Run(() => throw new IOException("original error"),
            _ => throw new InvalidOperationException("no dialog"), log));
        var text = File.ReadAllText(Path.Combine(temp.Path, "startup.log"));
        Assert.Contains("original error", text);
        Assert.Contains("no dialog", text);
    }
}
