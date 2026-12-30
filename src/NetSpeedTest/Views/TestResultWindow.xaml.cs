using System.Windows;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;
using NetSpeedTest.Services;

namespace NetSpeedTest.Views;

public partial class TestResultWindow : Window
{
    private readonly Action? _exportAction;

    public TestResultWindow(TestMode testMode, double elapsed, double? dlRate,
        double? ulRate, long totalBytes,
        double? totalAvg, double? lanLat, double? wanLat, double? jitter,
        double? packetLoss,
        Action? exportAction = null,
        IEnumerable<SpeedTestResult>? nicResults = null, string? notice = null, bool cancelled = false)
    {
        _exportAction = exportAction;
        InitializeComponent();
        if (cancelled || !string.IsNullOrEmpty(notice))
        {
            Title = LocalizationService.Get(cancelled ? "Launch_Cancelled" :
                dlRate.HasValue || ulRate.HasValue ? "Launch_AdapterPartial" : "Launch_AdapterFailed");
            SuccessIcon.Visibility = Visibility.Collapsed;
            ResultNotice.Text = notice ?? Title;
            if (ResultNotice.Text != Title) ResultNotice.Visibility = Visibility.Visible;
        }
        MaxHeight = Math.Min(MaxHeight, SystemParameters.WorkArea.Height * 0.94);
        MaxWidth = SystemParameters.WorkArea.Width * 0.94;
        SourceInitialized += (_, _) => WindowHelper.ApplyWindowChrome(this);

        Logger.Log($"[D-DLG] received: lanLat={lanLat:F1} wanLat={wanLat:F1} jitter={jitter:F1}");

        if (testMode == TestMode.Upload)
            DownloadRow.Visibility = Visibility.Collapsed;
        else if (testMode == TestMode.Download)
            UploadRow.Visibility = Visibility.Collapsed;

        TotalAvgRow.Visibility = testMode == TestMode.Full ? Visibility.Visible : Visibility.Collapsed;

        // 明细使用自己的模板名称域，通过列表传递本次测速的方向，避免展示未测速方向的零值。
        NicResultsList.DataContext = new { Download = DownloadRow.Visibility, Upload = UploadRow.Visibility };
        NicResultsList.ItemsSource = nicResults;
        NicResultsPanel.Visibility = NicResultsList.HasItems ? Visibility.Visible : Visibility.Collapsed;

        ElapsedValue.Text = FormatHelper.FormatDuration(elapsed);
        DlValue.Text = FormatHelper.FormatRate(dlRate);
        UlValue.Text = FormatHelper.FormatRate(ulRate);
        TotalAvgValue.Text = FormatHelper.FormatRate(totalAvg);
        TotalBytesValue.Text = FormatHelper.FormatBytes(totalBytes);
        LanValue.Text = FormatHelper.FormatLatency(lanLat);
        JitterValue.Text = FormatHelper.FormatLatency(jitter);
        WanValue.Text = FormatHelper.FormatLatency(wanLat);
        PacketLossValue.Text = FormatHelper.FormatPacketLoss(packetLoss);
    }

    internal string BuildClipboardText()
    {
        var sb = new System.Text.StringBuilder();
        void Add(string key, string value) => sb.AppendLine($"{LocalizationService.Get(key)}: {value}");

        sb.AppendLine(LocalizationService.Get("Dlg_ResultSummary"));
        if (!string.IsNullOrEmpty(ResultNotice.Text)) sb.AppendLine(ResultNotice.Text);
        if (DownloadRow.Visibility == Visibility.Visible) Add("Res_Download", DlValue.Text);
        if (UploadRow.Visibility == Visibility.Visible) Add("Res_Upload", UlValue.Text);
        if (TotalAvgRow.Visibility == Visibility.Visible) Add("Res_TotalAvg", TotalAvgValue.Text);
        Add("Res_TotalTraffic", TotalBytesValue.Text);
        Add("Res_Lan", LanValue.Text);
        Add("Res_Jitter", JitterValue.Text);
        Add("Res_Wan", WanValue.Text);
        Add("Res_PacketLoss", PacketLossValue.Text);
        Add("Res_Duration", ElapsedValue.Text);
        return sb.ToString().TrimEnd();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(BuildClipboardText());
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
