using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using NetSpeedTest.Models;
using NetSpeedTest.Helpers;
using NetSpeedTest.Services;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace NetSpeedTest.ViewModels;

/// <summary>
/// 历史记录页 ViewModel
/// </summary>
public partial class HistoryViewModel : ObservableObject
{
    private readonly DataService _dataService;
    private const int PageSize = 20;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private int _refreshQueued;
    private bool _refreshAfterLoad;

    [ObservableProperty]
    private bool _hasHistory;

    private int _statsVersion;

    // ==================== 可绑定属性 ====================

    /// <summary>
    /// 历史记录列表
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<SpeedTestResult> _records = new();

    /// <summary>
    /// 当前页码
    /// </summary>
    [ObservableProperty]
    private int _pageNumber = 1;

    /// <summary>
    /// 总页数
    /// </summary>
    [ObservableProperty]
    private int _totalPages = 1;

    /// <summary>
    /// 上一页是否可用
    /// </summary>
    [ObservableProperty]
    private bool _canGoPrevious;

    /// <summary>
    /// 下一页是否可用
    /// </summary>
    [ObservableProperty]
    private bool _canGoNext;

    /// <summary>
    /// 选中的记录
    /// </summary>
    [ObservableProperty]
    private SpeedTestResult? _selectedRecord;

    [ObservableProperty]
    private SpeedTestStats _stats = new();

    /// <summary>
    /// 记录列表是否正在加载
    /// </summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>
    /// 统计栏是否正在加载
    /// </summary>
    [ObservableProperty]
    private bool _isStatsLoading;

    private bool CanDeleteRecord => SelectedRecord != null;

    partial void OnSelectedRecordChanged(SpeedTestResult? value)
    {
        DeleteRecordCommand.NotifyCanExecuteChanged();
    }

    // ==================== 构造函数 ====================

    public HistoryViewModel(DataService dataService)
    {
        _dataService = dataService;
        // DataService 是单例，离开的历史页须能被回收。
        WeakEventManager<DataService, EventArgs>.AddHandler(dataService, nameof(DataService.HistoryChanged), OnHistoryChanged);
        _ = LoadPageAsync(1, loadStatsAfter: true);
    }

    // ==================== 数据加载 ====================

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        if (_dispatcher.HasShutdownStarted || Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        _dispatcher.InvokeAsync(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (IsLoading) _refreshAfterLoad = true;
            else _ = LoadPageAsync(PageNumber, loadStatsAfter: true);
        }, DispatcherPriority.Background);
    }

    private async Task LoadPageAsync(int page, bool loadStatsAfter)
    {
        if (IsLoading) return;
        IsLoading = true;
        CanGoPrevious = CanGoNext = false;
        try
        {
            do
            {
                // 若查询期间又发生写入，丢弃旧结果，合并为一次重新查询。
                _refreshAfterLoad = false;
                var current = await Task.Run(() =>
                {
                    var count = _dataService.GetRecordCount();
                    var pages = Math.Max(1, (int)Math.Ceiling(count / (double)PageSize));
                    var target = Math.Clamp(page, 1, pages);
                    return (count, pages, target, rows: _dataService.GetRecords(target, PageSize));
                });
                if (_refreshAfterLoad)
                {
                    loadStatsAfter = true;
                    continue;
                }
                var selectedId = SelectedRecord?.Id;
                Records = new ObservableCollection<SpeedTestResult>(current.rows);
                SelectedRecord = Records.FirstOrDefault(r => r.Id == selectedId);
                HasHistory = current.count != 0;
                PageNumber = current.target;
                TotalPages = current.pages;
            } while (_refreshAfterLoad);
        }
        catch (Exception ex)
        {
            Logger.Log($"History load failed: {ex.Message}");
            Records = new();
            SelectedRecord = null;
            HasHistory = false;
            PageNumber = TotalPages = 1;
        }
        finally
        {
            IsLoading = false;
            CanGoPrevious = PageNumber > 1;
            CanGoNext = PageNumber < TotalPages;
        }

        if (loadStatsAfter) _ = LoadStatsAsync();
    }

    private async Task LoadStatsAsync()
    {
        var version = Interlocked.Increment(ref _statsVersion);
        IsStatsLoading = true;

        try
        {
            var stats = await Task.Run(() => _dataService.GetStatistics());
            if (version == Volatile.Read(ref _statsVersion))
                Stats = stats;
        }
        catch (Exception ex)
        {
            Logger.Log($"History stats load failed: {ex.Message}");
        }
        finally
        {
            if (version == Volatile.Read(ref _statsVersion))
                IsStatsLoading = false;
        }
    }

    // ==================== 命令 ====================

    /// <summary>
    /// 上一页
    /// </summary>
    [RelayCommand]
    private async Task PreviousPageAsync()
    {
        if (IsLoading || PageNumber <= 1) return;
        await LoadPageAsync(PageNumber - 1, loadStatsAfter: false);
    }

    /// <summary>
    /// 下一页
    /// </summary>
    [RelayCommand]
    private async Task NextPageAsync()
    {
        if (IsLoading || PageNumber >= TotalPages) return;
        await LoadPageAsync(PageNumber + 1, loadStatsAfter: false);
    }

    /// <summary>
    /// 删除选中的记录
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeleteRecord))]
    private async Task DeleteRecordAsync()
    {
        if (IsLoading || SelectedRecord == null) return;
        var id = SelectedRecord.Id;

        var result = MessageBox.Show(
            "确定要删除这条测速记录吗？",
            "确认删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            await Task.Run(() => _dataService.DeleteRecord(id));
        }
        catch (Exception ex)
        {
            Logger.Log($"Delete record failed: {ex.Message}");
            MessageBox.Show($"删除失败: {ex.Message}", "NetSpeedTest", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task ClearAllRecordsAsync()
    {
        if (IsLoading) return;

        var result = MessageBox.Show(
            "确定要清除所有历史记录吗？此操作不可撤销。",
            "确认清除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes) return;

        try
        {
            await Task.Run(() => _dataService.ClearAllRecords());
        }
        catch (Exception ex)
        {
            Logger.Log($"Clear history failed: {ex.Message}");
            MessageBox.Show($"清除失败: {ex.Message}", "NetSpeedTest", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        try
        {
            var dialog = new SaveFileDialog
            {
                Filter = "CSV 文件 (*.csv)|*.csv",
                Title = "导出历史记录",
                FileName = $"speedtest_history_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
            };
            if (dialog.ShowDialog() != true) return;

            var path = dialog.FileName;
            int totalExported = await Task.Run(() => WriteCsv(_dataService, path));
            MessageBox.Show($"已导出 {totalExported} 条记录", "导出成功", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { MessageBox.Show($"导出失败: {ex.Message}", "NetSpeedTest"); }
    }

    internal static int WriteCsv(DataService data, string filePath)
    {
        // 在目标目录写完再替换，避免读取或写入失败时破坏原文件。
        var destination = Path.GetFullPath(filePath);
        var tempPath = Path.Combine(Path.GetDirectoryName(destination)!, Path.GetRandomFileName());
        var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write);
        try
        {
            int totalExported = 0;
            using (stream)
            using (var writer = new StreamWriter(stream, System.Text.Encoding.UTF8))
            {
                writer.WriteLine("Time,Type,Profile,Threads,DownloadAvg(Mbps),UploadAvg(Mbps),LANLatency(ms),WANLatency(ms),PacketLoss(%),TotalAvg(Mbps),TotalBytes,Duration(s),Adapter,BatchId");
                foreach (var record in data.EnumerateAllRecords())
                {
                    writer.WriteLine(FormatCsvRow(record));
                    totalExported++;
                }
            }
            File.Move(tempPath, destination, overwrite: true);
            return totalExported;
        }
        catch
        {
            try { File.Delete(tempPath); }
            catch (Exception ex) { Logger.Log($"CSV cleanup failed: {ex.Message}"); }
            throw;
        }
    }

    internal static string FormatCsvRow(SpeedTestResult r) => string.Create(CultureInfo.InvariantCulture,
        $"{r.Timestamp:yyyy-MM-dd HH:mm:ss},{EscapeCsv(r.TestType)},{EscapeCsv(r.NodeName)},{r.ThreadCount}," +
        $"{FormatCsv(r.DownloadMbps)},{FormatCsv(r.UploadMbps)},{FormatCsvLatency(r.LatencyMs)}," +
        $"{FormatCsvLatency(r.WanLatencyMs)},{FormatCsv(r.PacketLoss)},{FormatCsv(r.AverageTotalMbps)},{r.TotalBytes},{r.DurationSeconds:F1}," +
        $"{EscapeCsv(r.NetworkAdapterName)},{EscapeCsv(r.BatchId)}");

    private static string EscapeCsv(string? s) => $"\"{(s ?? "").Replace("\"", "\"\"")}\"";
    private static string FormatCsv(double? v) => v.HasValue && !double.IsNaN(v.Value) ? v.Value.ToString("F1", CultureInfo.InvariantCulture) : "";
    // CSV 保留可回读的毫秒数，不把亚毫秒结果取整成零或写成界面用的“<1”。
    private static string FormatCsvLatency(double? v) => v is > 0 && double.IsFinite(v.Value)
        ? v.Value.ToString("R", CultureInfo.InvariantCulture) : "";
}
