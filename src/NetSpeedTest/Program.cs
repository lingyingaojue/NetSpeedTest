using System.Windows;
using NetSpeedTest.Services;
using NetSpeedTest.Storage;

namespace NetSpeedTest;

internal static class Program
{
    [STAThread]
    public static int Main() => Run(() =>
    {
        Logger.Enabled = Environment.GetCommandLineArgs().Contains("--debug");
        Logger.Startup.Write($"Startup begin: {Helpers.AppVersion.UserAgent}, base={AppContext.BaseDirectory}");
        var app = new App();
        Logger.Startup.Write("Loading application resources.");
        app.InitializeComponent();
        return app.Run();
    }, message => MessageBox.Show(message, "启动错误", MessageBoxButton.OK, MessageBoxImage.Error), Logger.Startup);

    // 这里还没有可用的 WPF 主窗口。即使诊断日志或对话框不可用，也必须返回失败码。
    internal static int Run(Func<int> start, Action<string> showError, LogFile log)
    {
        try
        {
            return start();
        }
        catch (Exception ex)
        {
            var path = log.Write($"Startup failed: {ex}");
            var detail = ex is StartupDataDirectoryException ? ex.Message : $"应用启动失败：{ex.Message}";
            if (ex is not StartupDataDirectoryException && ex.GetBaseException() != ex)
                detail += $"\n原因：{ex.GetBaseException().Message}";

            var diagnostic = path == null ? "无法写入启动日志，请检查目录权限和磁盘空间。" : $"诊断日志：{path}";
            try
            {
                showError($"{detail}\n\n{diagnostic}\n请保留原有数据和设置。若单文件版无法启动，可尝试完整文件夹版。");
            }
            catch (Exception error)
            {
                log.Write($"Startup failure dialog failed: {error}");
            }
            return 1;
        }
    }
}
