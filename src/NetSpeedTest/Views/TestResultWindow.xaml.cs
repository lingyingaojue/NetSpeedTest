using System.Linq;
using System.Windows;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;
using NetSpeedTest.Services;

namespace NetSpeedTest.Views;

public partial class TestResultWindow : Window
{
    private readonly Action? _exportAction;

    public TestResultWindow(TestMode testMode, double elapsed, double dlRate,
        double? ulRate, long totalBytes,
        double totalAvg, double lanLat, double wanLat, double jitter,
        double packetLoss,
        Action? exportAction = null,
        IEnumerable<SpeedTestResult>? nicResults = null)
    {
        _exportAction = exportAction;
        InitializeComponent();
        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height * 0.94);
        MaxWidth = SystemParameters.WorkArea.Width * 0.94;
        SourceInitialized += (_, _) => WindowHelper.ApplyWindowChrome(this);

        NicResultsList.ItemsSource = nicResults;
        var hasNicResults = nicResults != null && nicResults.Any();
        NicResultsPanel.Visibility = hasNicResults ? Visibility.Visible : Visibility.Collapsed;
        Logger.Log($"[D-DLG] received: lanLat={lanLat:F1} wanLat={wanLat:F1} jitter={jitter:F1}");

        if (testMode == TestMode.Upload)
            DownloadRow.Visibility = Visibility.Collapsed;
        else if (testMode == TestMode.Download)
            UploadRow.Visibility = Visibility.Collapsed;

        TotalAvgRow.Visibility = testMode == TestMode.Full ? Visibility.Visible : Visibility.Collapsed;

        ElapsedValue.Text = FormatHelper.FormatDuration(elapsed);
        DlValue.Text = FormatHelper.FormatRate(dlRate);
        UlValue.Text = FormatHelper.FormatRate(ulRate);
        TotalAvgValue.Text = FormatHelper.FormatRate(totalAvg);
        TotalBytesValue.Text = FormatHelper.FormatBytes(totalBytes);
        LanValue.Text = FormatHelper.FormatLatency(lanLat);
        JitterValue.Text = FormatHelper.FormatLatency(jitter);
        WanValue.Text = FormatHelper.FormatLatency(wanLat);
        PacketLossValue.Text = $"{packetLoss:F1}%";
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("NetSpeedTest 测速结果");
            if (DownloadRow.Visibility == Visibility.Visible)
                sb.AppendLine($"下载平均速度: {DlValue.Text}");
            if (UploadRow.Visibility == Visibility.Visible)
                sb.AppendLine($"上传平均速度: {UlValue.Text}");
            if (TotalAvgRow.Visibility == Visibility.Visible)
                sb.AppendLine($"总均速: {TotalAvgValue.Text}");
            sb.AppendLine($"总流量: {TotalBytesValue.Text}");
            sb.AppendLine($"内网平均延迟: {LanValue.Text}");
            sb.AppendLine($"平均抖动延迟: {JitterValue.Text}");
            sb.AppendLine($"外网平均延迟: {WanValue.Text}");
            sb.AppendLine($"丢包率: {PacketLossValue.Text}");
            sb.AppendLine($"测速时长: {ElapsedValue.Text}");
            Clipboard.SetText(sb.ToString().TrimEnd());
            CopyStatus.Text = LocalizationService.Get("Dlg_ResultCopied");
        }
        catch (Exception ex)
        {
            Logger.Log($"Copy test result failed: {ex.Message}");
            CopyStatus.Text = LocalizationService.Get("Dlg_CopyFailed");
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        try { _exportAction?.Invoke(); }
        catch (Exception ex)
        {
            MessageBox.Show(string.Format(LocalizationService.Get("Dlg_ExportFailed"), ex.Message),
                "NetSpeedTest", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
