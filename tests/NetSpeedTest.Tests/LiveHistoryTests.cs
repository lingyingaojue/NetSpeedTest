using System.Diagnostics;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Models;
using NetSpeedTest.ViewModels;
using NetSpeedTest.Views;
using Xunit;

namespace NetSpeedTest.Tests;

public partial class ThemeIntegrationTests
{
    private static void WaitForHistory(Func<bool> ready)
    {
        var watch = Stopwatch.StartNew();
        while (!ready() && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background)
                { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        Assert.True(ready(), "The open history page did not reflect the committed database change.");
    }

    [Fact]
    public void Open_history_follows_background_writes_and_web_deletes_including_the_last_page()
    {
        using var ctx = new WebApiTestContext();
        _wpf.Run(() =>
        {
            var vm = new HistoryViewModel(ctx.Data);
            var page = new HistoryPage { DataContext = vm };
            ArrangeManagementPage(page);
            WaitForHistory(() => !vm.IsLoading && !vm.IsStatsLoading);
            Assert.Empty(vm.Records);

            var write = Task.Run(() =>
            {
                for (int i = 1; i <= 21; i++)
                    ctx.Data.SaveResult(new SpeedTestResult { NodeName = $"node-{i}", DownloadMbps = i });
            });
            WaitForHistory(() => write.IsCompletedSuccessfully && !vm.IsLoading && !vm.IsStatsLoading &&
                vm.Records.Count == 20 && vm.Stats.TotalCount == 21);
            Assert.Equal(21d, vm.Stats.MaxDownloadMbps);
            Assert.True(vm.CanGoNext);
            vm.NextPageCommand.Execute(null);
            WaitForHistory(() => vm.PageNumber == 2 && !vm.IsLoading);
            var last = Assert.Single(vm.Records);
            vm.SelectedRecord = last;
            var delete = Task.Run(() => ctx.DispatchAsync("DELETE", "/api/history",
                query: new Dictionary<string, string>() { ["id"] = last.Id.ToString() }));
            WaitForHistory(() => delete.IsCompletedSuccessfully && !vm.IsLoading && !vm.IsStatsLoading &&
                vm.PageNumber == 1 && vm.Stats.TotalCount == 20 && vm.Records.Count == 20);
            Assert.Null(vm.SelectedRecord);
            Assert.False(vm.CanGoNext);
            Assert.False(vm.CanGoPrevious);

            var clear = Task.Run(() => ctx.DispatchAsync("DELETE", "/api/history",
                query: new Dictionary<string, string>() { ["all"] = "true" }));
            WaitForHistory(() => clear.IsCompletedSuccessfully && !vm.IsLoading && !vm.IsStatsLoading &&
                vm.Stats.TotalCount == 0 && vm.Records.Count == 0);
            Assert.Equal(1, vm.TotalPages);
            Assert.Null(vm.Stats.MaxDownloadMbps);
            GC.KeepAlive(page);
        });
    }

    [Fact]
    public void History_export_is_available_when_the_first_page_is_unreadable()
    {
        using var ctx = new WebApiTestContext();
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = System.IO.Path.Combine(ctx.Temp.Path, "api.db"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE ids(i) AS (VALUES(1) UNION ALL SELECT i + 1 FROM ids WHERE i < 21)
            INSERT INTO SpeedTestRecords
              (Timestamp, NodeName, NetworkAdapterName, BytesDownloaded, BytesUploaded, DurationSeconds)
            SELECT CASE i WHEN 1 THEN '2026-02-03' ELSE 'invalid' END, 'n', 'nic', i, i, 3 FROM ids;
            """;
        command.ExecuteNonQuery();
        _wpf.Run(() =>
        {
            var vm = new HistoryViewModel(ctx.Data);
            var page = new HistoryPage { DataContext = vm };
            WaitForHistory(() => !vm.IsLoading && !vm.IsStatsLoading && vm.Stats.TotalCount == 21);
            ArrangeManagementPage(page);
            Assert.Empty(vm.Records);
            Assert.True(vm.CanGoNext);
            var export = Assert.Single(FindVisualChildren<Button>(page), b => b.Command == vm.ExportCsvCommand);
            Assert.True(export.IsEnabled);
            vm.NextPageCommand.Execute(null);
            WaitForHistory(() => !vm.IsLoading && vm.PageNumber == 2);
            Assert.Equal(1, Assert.Single(vm.Records).Id);
        });
    }
}
