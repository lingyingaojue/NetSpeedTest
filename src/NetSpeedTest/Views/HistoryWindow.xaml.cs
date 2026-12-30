using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;
using NetSpeedTest.Services;

namespace NetSpeedTest.Views;

public partial class HistoryPage : UserControl
{
    public HistoryPage()
    {
        InitializeComponent();
    }

    private void DataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) ShowRowDetails(e);
    }

    private void DataGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) ShowRowDetails(e);
    }

    private void Details_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is SpeedTestResult record && HistoryGrid.IsEnabled)
            ShowDetails(record);
    }

    private void ShowRowDetails(RoutedEventArgs e)
    {
        // Only the originating row can open details. A header/scrollbar click must not reuse a stale selection.
        if (e.OriginalSource is not DependencyObject origin ||
            HistoryGrid.ContainerFromElement(origin) is not DataGridRow { Item: SpeedTestResult r } ||
            !HistoryGrid.IsEnabled) return;

        e.Handled = true;
        ShowDetails(r);
    }

    private void ShowDetails(SpeedTestResult r)
    {
        var details = new[]
        {
            Field("Hist_Time", r.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")),
            Field("Hist_Type", HistoryModeConverter.Display(r.TestType)),
            Field("Hist_DlAvg", FormatHelper.FormatRate(r.DownloadMbps)),
            Field("Hist_UlAvg", FormatHelper.FormatRate(r.UploadMbps)),
            Field("Hist_WanAvg", FormatHelper.FormatLatency(r.WanLatencyMs)),
            Field("Hist_LanAvg", FormatHelper.FormatLatency(r.LatencyMs)),
            Field("Hist_Loss", FormatHelper.FormatPacketLoss(r.PacketLoss)),
            Field("Hist_TotalAvg", FormatHelper.FormatRate(r.AverageTotalMbps)),
            Field("Hist_Traffic", FormatHelper.FormatBytes(r.TotalBytes)),
            Field("Hist_Duration", FormatHelper.FormatDuration(r.DurationSeconds)),
            Field("Hist_Adapter", r.NetworkAdapterName),
            Field("Hist_Profile", r.NodeName),
            Field("Hist_Threads", r.ThreadCount.ToString())
        };
        var text = string.Join(Environment.NewLine, details);
        if (!string.IsNullOrEmpty(r.ErrorMessage)) text = r.ErrorMessage + Environment.NewLine + text;
        MessageBox.Show(Window.GetWindow(this), text,
            LocalizationService.Get("Mg_RecordDetails"), MessageBoxButton.OK, MessageBoxImage.Information);

        static string Field(string key, string value) => $"{LocalizationService.Get(key)}: {value}";
    }
}

/// <summary>Localize known modes only for display; preserve legacy record values and CSV data.</summary>
public sealed class HistoryModeConverter : IValueConverter
{
    internal static string Display(string value)
    {
        var mode = TestModeExtensions.FromTestType(value);
        return mode.ToTestType() == value ? LocalizationService.Get(mode.DisplayNameKey()) : value;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string mode ? Display(mode) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
