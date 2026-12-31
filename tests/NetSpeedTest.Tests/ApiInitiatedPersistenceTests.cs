using System;
using System.Collections.ObjectModel;
using System.Reflection;
using System.IO;
using System.Text.Json;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using NetSpeedTest.Models;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// BUG-API-SAVE-008 回归：经 Web API 发起的测速（不弹结果窗）也必须落库并刷新“最近结果/历史”。
/// MainViewModel 构造函数依赖 WPF Application/Dispatcher、真实网卡枚举与 SQLite，无头 xUnit 无法完整构造；
/// 这里用 GetUninitializedObject 取得未运行构造函数的裸实例，只注入被测方法 PersistResultAndUpdateRecentAsync
/// 实际触碰的 _recentRecords 字段与 internal PersistHook 落库缝，从而在不写真实库、不弹窗的前提下验证
/// “持久化不受 showDialog/API 标记门控”。模态结果窗（ShowDialog）本身只能由 GUI/真机回归覆盖。
/// </summary>
public class ApiInitiatedPersistenceTests
{
    private static MainViewModel NewBareViewModel()
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        var field = typeof(MainViewModel).GetField("_recentRecords", BindingFlags.NonPublic | BindingFlags.Instance)
                    ?? throw new InvalidOperationException("未找到 _recentRecords 字段");
        field.SetValue(vm, new ObservableCollection<SpeedTestResult>());
        return vm;
    }

    private static SpeedTestResult SampleResult() => new()
    {
        TestType = "下载",
        DownloadMbps = 123.45
    };

    [Fact]
    public async Task ApiInitiated_persistsResult_and_updates_recent_even_without_dialog()
    {
        var vm = NewBareViewModel();
        vm.MarkApiInitiatedTest();                       // 模拟 Web API 发起（FinishTest 据此令 showDialog=false）
        var result = SampleResult();
        var tcs = new TaskCompletionSource<SpeedTestResult>();
        var calls = 0;
        vm.PersistHook = r => { calls++; tcs.TrySetResult(r); };

        var saving = vm.PersistResultAndUpdateRecentAsync(result);         // 持久化已与弹窗解耦，应无条件执行

        var persisted = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(result, persisted);                 // 恰好落库一次，落的就是本次结果
        Assert.True(await saving);
        Assert.Equal(1, calls);
        Assert.True(vm.HasRecentResult);                // 最近结果同步更新，不等 DB flush
        Assert.NotNull(vm.RecentDownloadMbps);
        Assert.Equal(123.45, vm.RecentDownloadMbps!.Value, 6);
        Assert.Single(vm.RecentRecords);
        Assert.Same(result, vm.RecentRecords[0]);
    }

    [Fact]
    public async Task GuiPath_still_persists_and_updates_recent_no_regression()
    {
        var vm = NewBareViewModel();                    // 不置 API 标记 => GUI 路径（showDialog=true）
        var result = SampleResult();
        var tcs = new TaskCompletionSource<SpeedTestResult>();
        var calls = 0;
        vm.PersistHook = r => { calls++; tcs.TrySetResult(r); };

        var saving = vm.PersistResultAndUpdateRecentAsync(result);

        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await saving);
        Assert.Equal(1, calls);                         // GUI 路径仍落库，不回归
        Assert.True(vm.HasRecentResult);
        Assert.Single(vm.RecentRecords);
        Assert.Same(result, vm.RecentRecords[0]);
    }

    [Fact]
    public async Task Persist_throws_is_caught_and_does_not_break_recent_update()
    {
        var vm = NewBareViewModel();
        var result = SampleResult();
        var tcs = new TaskCompletionSource<SpeedTestResult>();
        vm.PersistHook = r =>
        {
            try { throw new InvalidOperationException("disk full"); }
            finally { tcs.TrySetResult(r); }            // 证明落库委托确实在后台被调到
        };

        var saving = vm.PersistResultAndUpdateRecentAsync(result);        // 落库异常由后台 try/catch 吞掉并记日志，不得外溢

        await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(await saving);
        Assert.True(vm.HasRecentResult);                // 落库失败不影响“最近结果/历史”UI 状态
        Assert.Single(vm.RecentRecords);
        Assert.Same(result, vm.RecentRecords[0]);
    }

    [Fact]
    public async Task Multi_adapter_result_is_immediately_exportable_but_completion_waits_for_all_rows()
    {
        var vm = NewBareViewModel();
        var rows = new List<SpeedTestResult> { SampleResult(), SampleResult(), SampleResult() };
        var aggregate = MeasurementSummary.CreateBatch(rows, TestMode.Download);
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var persisted = new List<SpeedTestResult>();
        vm.PersistHook = row =>
        {
            started.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            persisted.Add(row);
        };
        var saving = vm.PersistResultAndUpdateRecentAsync(aggregate, rows);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(saving.IsCompleted);
            Assert.Equal(aggregate.DownloadMbps, vm.RecentDownloadMbps);
            Assert.Equal(rows.AsEnumerable().Reverse(), vm.RecentRecords);
        }
        finally { release.Set(); }
        Assert.True(await saving.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(rows, persisted);
        Assert.DoesNotContain(aggregate, persisted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Export_keeps_the_selected_test_when_a_web_test_finishes_in_the_save_dialog(bool multiple)
    {
        using var ctx = new WebApiTestContext();
        var vm = NewBareViewModel();
        vm.PersistHook = ctx.Data.SaveResult;
        var first = SampleResult();
        first.NodeName = "原配置";
        first.NetworkAdapterName = "A";
        first.LatencyMs = 0.125;
        first.TotalBytes = 500;
        first.UrlDetails = [new() { Host = "example.org", BytesDownloaded = 420 }];
        var rows = new List<SpeedTestResult> { first, new() { NetworkAdapterName = "B", ErrorMessage = "offline" } };
        var result = multiple ? MeasurementSummary.CreateBatch(rows, TestMode.Download) : first;
        Assert.True(await vm.PersistResultAndUpdateRecentAsync(result, multiple ? rows : null));
        var path = Path.Combine(ctx.Temp.Path, "测速报告.json");
        Task<bool>? nextSave = null;
        Assert.Equal(path, vm.ExportReport(() =>
        {
            first.UrlDetails[0].BytesDownloaded = 0;
            rows[1].ErrorMessage = "changed";
            nextSave = vm.PersistResultAndUpdateRecentAsync(new() { NodeName = "other", UploadMbps = 10 });
            return path;
        }));
        Assert.True(await nextSave!);
        using var report = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = report.RootElement;
        Assert.Equal(multiple, root.TryGetProperty("Aggregate", out var aggregate));
        var captured = multiple ? aggregate : root;
        Assert.Equal(first.NodeName, captured.GetProperty("NodeName").GetString());
        Assert.Equal(500L, captured.GetProperty("TotalBytes").GetInt64());
        Assert.Equal(420L, captured.GetProperty("UrlDetails")[0].GetProperty("BytesDownloaded").GetInt64());
        Assert.Equal(10d, vm.RecentUploadMbps);
        var csv = Path.Combine(ctx.Temp.Path, "history.csv");
        var savedRows = ctx.Data.GetRecords();
        Assert.Equal(multiple ? 3 : 2, HistoryViewModel.WriteCsv(ctx.Data, csv));
        var lines = File.ReadAllLines(csv).Skip(1).ToArray();
        Assert.Equal(savedRows.Select(HistoryViewModel.FormatCsvRow), lines);
        var savedFirst = Assert.Single(savedRows, r => r.NetworkAdapterName == "A");
        var jsonFirst = multiple ? root.GetProperty("NicResults")[0] : root;
        Assert.Equal(savedFirst.DownloadMbps, jsonFirst.GetProperty("DownloadMbps").GetDouble());
        Assert.Equal(savedFirst.LatencyMs, jsonFirst.GetProperty("LatencyMs").GetDouble());
        Assert.Equal(savedFirst.TotalBytes, jsonFirst.GetProperty("TotalBytes").GetInt64());
        Assert.Contains(lines, line => line.Contains(",0.125,") && line.EndsWith($",\"A\",\"{result.BatchId}\""));
        if (!multiple) return;
        Assert.Equal(result.BatchId, root.GetProperty("BatchId").GetString());
        var nicResults = root.GetProperty("NicResults");
        Assert.Equal(2, nicResults.GetArrayLength());
        Assert.Equal("offline", nicResults[1].GetProperty("ErrorMessage").GetString());
        Assert.Equal(JsonValueKind.Null, nicResults[1].GetProperty("DownloadMbps").ValueKind);
        var saved = ctx.Data.GetRecords().Where(r => r.BatchId == result.BatchId).ToList();
        Assert.Equal(nicResults.GetArrayLength(), saved.Count);
        Assert.Equal(captured.GetProperty("TotalBytes").GetInt64(), saved.Sum(r => r.TotalBytes));
        Assert.Equal("offline", Assert.Single(saved, r => r.NetworkAdapterName == "B").ErrorMessage);
    }

    [Fact]
    public async Task Cancelled_batch_exports_partial_measurements_and_preserves_separate_failure()
    {
        using var ctx = new WebApiTestContext();
        var vm = NewBareViewModel();
        vm.PersistHook = ctx.Data.SaveResult;
        var rows = new List<SpeedTestResult>
        {
            new() { NetworkAdapterName = "A", ErrorMessage = "offline", DownloadMbps = 123, TotalBytes = 10 },
            new() { NetworkAdapterName = "B", WasCancelled = true, ErrorMessage = "已取消",
                DownloadMbps = 5, PeakMbps = 9, TotalBytes = 200 },
            new() { NetworkAdapterName = "C", WasCancelled = true, ErrorMessage = "已取消" }
        };
        var result = MeasurementSummary.CreateBatch(rows, TestMode.Download);
        Assert.Equal(5, result.AverageTotalMbps);
        Assert.Equal(9, result.PeakMbps);
        Assert.Equal(210, result.TotalBytes);
        Assert.True(await vm.PersistResultAndUpdateRecentAsync(result, rows));
        var path = Path.Combine(ctx.Temp.Path, "cancel.json");
        Assert.Equal(path, vm.ExportReport(() => path));
        using var report = JsonDocument.Parse(File.ReadAllBytes(path));
        var details = report.RootElement.GetProperty("NicResults");
        var records = ctx.Data.GetRecords();
        Assert.Equal(3, records.Count);
        Assert.Equal(3, details.GetArrayLength());
        Assert.NotNull(result.BatchId);
        foreach (var row in details.EnumerateArray())
        {
            Assert.False(row.TryGetProperty("WasCancelled", out _));
            var saved = Assert.Single(records, r => r.NetworkAdapterName == row.GetProperty("NetworkAdapterName").GetString());
            Assert.Equal(result.BatchId, saved.BatchId);
            Assert.Equal(saved.TotalBytes, row.GetProperty("TotalBytes").GetInt64());
            Assert.Equal(saved.ErrorMessage, row.GetProperty("ErrorMessage").GetString());
            Assert.Equal(saved.NetworkAdapterName == "B" ? 5d : (double?)null, saved.DownloadMbps);
            Assert.Equal(saved.DownloadMbps, row.GetProperty("DownloadMbps").Deserialize<double?>());
        }
        var csv = Path.Combine(ctx.Temp.Path, "cancel.csv");
        Assert.Equal(3, HistoryViewModel.WriteCsv(ctx.Data, csv));
        Assert.Equal(records.Select(HistoryViewModel.FormatCsvRow), File.ReadAllLines(csv).Skip(1));
    }

    [Fact]
    public async Task Locked_report_keeps_original_and_leaves_no_temporary_file()
    {
        using var ctx = new WebApiTestContext();
        var vm = NewBareViewModel();
        vm.PersistHook = _ => { };
        Assert.True(await vm.PersistResultAndUpdateRecentAsync(SampleResult()));
        var folder = Directory.CreateDirectory(Path.Combine(ctx.Temp.Path, "out")).FullName;
        var file = Path.Combine(folder, "existing.json");
        File.WriteAllText(file, "{}");
        using (File.OpenRead(file))
        {
            var error = Record.Exception(() => vm.ExportReport(() => file));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        }
        Assert.Equal("{}", File.ReadAllText(file));
        Assert.Equal(file, Assert.Single(Directory.EnumerateFiles(folder)));
        Assert.Equal(file, vm.ExportReport(() => file));
        using var report = JsonDocument.Parse(File.ReadAllBytes(file));
        Assert.Equal(123.45, report.RootElement.GetProperty("DownloadMbps").GetDouble());
    }

    [Fact]
    public async Task Empty_or_cancelled_export_does_not_create_a_file_and_serialization_error_keeps_prior_report()
    {
        using var ctx = new WebApiTestContext();
        var vm = NewBareViewModel();
        Assert.Null(vm.ExportReport(() => throw new InvalidOperationException("no result")));
        vm.PersistHook = _ => { };
        Assert.True(await vm.PersistResultAndUpdateRecentAsync(new() { DownloadMbps = double.NaN }));
        Assert.Null(vm.ExportReport(() => null));
        var folder = Directory.CreateDirectory(Path.Combine(ctx.Temp.Path, "out")).FullName;
        var file = Path.Combine(folder, "existing.json");
        File.WriteAllText(file, "{}");
        Assert.Throws<ArgumentException>(() => vm.ExportReport(() => file));
        Assert.Equal("{}", File.ReadAllText(file));
        Assert.Equal(file, Assert.Single(Directory.EnumerateFiles(folder)));
    }
}
