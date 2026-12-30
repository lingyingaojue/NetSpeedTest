using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Configuration;
using NetSpeedTest.Services;

namespace NetSpeedTest.Views;

public partial class AboutPage : UserControl
{
    public List<ChangelogEntry> Changelog { get; } = new();

    /// <summary>
    /// 版本徽标文案，取自程序集版本（NetSpeedTest.csproj 的 &lt;Version&gt;）。
    /// </summary>
    public string VersionBadge { get; } = NetSpeedTest.Helpers.AppVersion.Short;

    public AboutPage()
    {
        InitializeComponent();
        var ad = (Application.Current as App)?.GetService<IConfiguration>().GetSection("Advertising");
        SponsorNameText.Text = ad?["SponsorName"] ?? LocalizationService.Get("Dlg_NoSponsor");
        SponsorDetailText.Text = ad?["SponsorDetail"] ?? "";

        Changelog.Add(new ChangelogEntry("V1.4.6", "2026-12-05", new()
        {
            "🚀 新增",
            "● 单文件发布脚本：自动完成发布、大小/版本/SHA256 校验，并生成中文使用说明",
            "● 免解压的自包含文件夹版，供单文件解压受系统限制的机器使用",
            "🛠️ 重构",
            "● SpeedTestService 按下载 / 上传 / 双向 / 多网卡 / 监控拆分，Web 服务改为 WebApiDispatcher + IAppHost",
            "● 移除服务定位器，测速模式改为枚举，设置统一由 SettingsStore 写入",
            "✅ 测试",
            "● 新增 DI、Web API、静态资源与安全校验回归测试，自动化用例达 446 个",
        }));
        DataContext = this;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is MainWindow mw)
            mw.ClosePage();
    }

    private void GitHub_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://github.com/lingyingaojue/NetSpeedTest") { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Log($"Open GitHub failed: {ex.Message}"); }
    }

    private void Website_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://lingyingaojue.github.io/NetSpeedTest/") { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Log($"Open website failed: {ex.Message}"); }
    }

    private void Email_Click(object sender, RoutedEventArgs e)
    {
        CopyContact("mashuo2010az@163.com", "mashuo2010az@163.com");
    }

    private void WeChat_Click(object sender, RoutedEventArgs e)
    {
        CopyContact("Smailboy2010", $"{LocalizationService.Get("About_WeChat")} Smailboy2010");
    }

    private void Qq_Click(object sender, RoutedEventArgs e)
    {
        CopyContact("Smailboy2010", $"{LocalizationService.Get("About_QQ")} Smailboy2010");
    }

    private void CopyContact(string value, string label)
    {
        try
        {
            Clipboard.SetText(value);
            CopyResultText.Text = $"{label} {LocalizationService.Get("About_Copied")}";
        }
        catch (Exception ex)
        {
            CopyResultText.Text = LocalizationService.Get("Dlg_CopyFailed");
            Logger.Log($"Copy contact failed: {ex.Message}");
        }
    }

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdateButton.IsEnabled = false;
        try
        {
            UpdateResultText.Text = LocalizationService.Get("Dlg_Checking");
            var config = ((App)Application.Current).GetService<IConfiguration>();
            var (status, info) = await Helpers.UpdateChecker.CheckAsync(config);
            switch (status)
            {
                case Helpers.CheckStatus.NoUpdate:
                    UpdateResultText.Text = LocalizationService.Get("Dlg_Current");
                    break;
                case Helpers.CheckStatus.HasUpdate when info != null:
                    UpdateResultText.Text = string.Format(LocalizationService.Get("Dlg_NewVersion"), info.Version);
                    ShowUpdateWindow(info);
                    break;
                case Helpers.CheckStatus.NotConfigured:
                    UpdateResultText.Text = LocalizationService.Get("Dlg_NotConfigured");
                    break;
                default:
                    UpdateResultText.Text = LocalizationService.Get("Dlg_CheckFailed");
                    break;
            }
        }
        catch (Exception ex)
        {
            UpdateResultText.Text = LocalizationService.Get("Dlg_CheckFailed");
            Logger.Log($"Check update error: {ex.Message}");
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private static void ShowUpdateWindow(NetSpeedTest.Helpers.UpdateInfo info)
    {
        if (Application.Current.Windows.OfType<Views.UpdateWindow>().Any()) return;
        var win = new Views.UpdateWindow(info.Version, info.Body, info.DownloadUrl)
        {
            Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w is MainWindow)
        };
        win.Show();
    }
}

public record ChangelogEntry(string Version, string Date, List<string> Details);
