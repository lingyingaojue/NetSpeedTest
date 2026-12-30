using System.Diagnostics;
using System.Windows;
using NetSpeedTest.Services;

namespace NetSpeedTest.Views;

public partial class UpdateWindow : Window
{
    private readonly string _downloadUrl;

    public UpdateWindow(string version, string body, string downloadUrl)
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height * 0.94;
        MaxWidth = SystemParameters.WorkArea.Width * 0.94;
        SourceInitialized += (_, _) => Helpers.WindowHelper.ApplyWindowChrome(this);
        TitleText.Text = string.Format(LocalizationService.Get("Dlg_NewVersion"), version);
        BodyText.Text = string.IsNullOrWhiteSpace(body) ? LocalizationService.Get("Dlg_NoReleaseNotes") : body;
        _downloadUrl = downloadUrl;
    }

    private void Download_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(_downloadUrl) { UseShellExecute = true }); }
        catch (Exception ex) { Logger.Log($"Open download failed: {ex.Message}"); }
        Close();
    }

    private void Later_Click(object sender, RoutedEventArgs e) => Close();
}
