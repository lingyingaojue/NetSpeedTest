using System;
using System.Globalization;
using System.IO;
using System.Linq;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Tests.Support;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// QA 补充：SQLite 历史记录的建表、写入、分页、计数、删除与清空。
/// 使用显式临时数据库路径（M6/M7）：<see cref="DataService"/> 收到路径后不再创建默认用户目录，
/// 因此测试既不污染真实 %LOCALAPPDATA% 数据库，也无需反射改私有字段。
/// 临时目录经 <see cref="TestPaths"/> 获取：%TEMP% 不可写时自动降级，不再挑环境。
/// 对应风险 RM-DATA-013。
/// </summary>
public sealed class DataServicePaginationTests : IDisposable
{
    private readonly TempDirectory _tempDir;
    private readonly DataService _data;

    public DataServicePaginationTests()
    {
        _tempDir = TestPaths.CreateTempDirectory("nst-qa-");
        _data = new DataService(Path.Combine(_tempDir.Path, "history.db"));

        _data.Initialize();
        _data.ClearAllRecords();
    }

    private SpeedTestResult MakeResult(int index) => new SpeedTestResult
    {
        Timestamp = new DateTime(2026, 9, 1, 12, 0, 0).AddSeconds(index),
        DownloadMbps = 100 + index,
        UploadMbps = 20 + index,
        LatencyMs = 5 + index,
        JitterMs = 1.5,
        PacketLoss = 0,
        NodeName = $"QA节点{index}",
        NetworkAdapterName = "QA-ETH",
        BytesDownloaded = 1000L * (index + 1),
        BytesUploaded = 500L * (index + 1),
        DurationSeconds = 30,
        ThreadCount = 128,
        PeakMbps = 120 + index,
        TestType = "下载"
    };

    [Fact]
    public void SaveAndPagination_ReturnsCorrectPagesAndTotal()
    {
        for (var i = 0; i < 25; i++)
            _data.SaveResult(MakeResult(i));

        Assert.Equal(25, _data.GetRecordCount());

        var page1 = _data.GetRecords(page: 1, pageSize: 20);
        var page2 = _data.GetRecords(page: 2, pageSize: 20);
        Assert.Equal(20, page1.Count);
        Assert.Equal(5, page2.Count);

        // 按时间倒序：第一页第一条是最新写入的记录。
        Assert.Equal("QA节点24", page1[0].NodeName);
        Assert.Equal(24 + 100, page1[0].DownloadMbps);
        // 页间不重复。
        Assert.Empty(page1.Select(r => r.Id).Intersect(page2.Select(r => r.Id)));
    }

    [Fact]
    public void PageSizeBoundary_LastPagePartial_AndBeyondLastEmpty()
    {
        for (var i = 0; i < 25; i++)
            _data.SaveResult(MakeResult(i));

        Assert.Equal(10, _data.GetRecords(1, 10).Count);
        Assert.Equal(5, _data.GetRecords(3, 10).Count);
        Assert.Empty(_data.GetRecords(4, 10));
    }

    [Fact]
    public async Task Api_history_extreme_page_does_not_wrap_to_first_page()
    {
        using var ctx = new WebApiTestContext();
        ctx.Data.SaveResult(MakeResult(1));
        var response = await ctx.DispatchAsync("GET", "/api/history", query: new Dictionary<string, string>
        {
            ["page"] = "2147483647", ["pageSize"] = "500"
        });
        Assert.Equal(200, response.Status);
        var json = WebApiTestContext.JsonOf(response.Payload);
        Assert.Equal(1, json.GetProperty("total").GetInt32());
        Assert.Empty(json.GetProperty("records").EnumerateArray());
    }

    [Fact]
    public async Task History_requires_explicit_clear_and_resets_cached_statistics()
    {
        using var ctx = new WebApiTestContext();
        ctx.Data.SaveResult(MakeResult(1));
        Assert.Equal(1, ctx.Data.GetStatistics().TotalCount);
        Assert.Equal(400, (await ctx.DispatchAsync("DELETE", "/api/history")).Status);
        Assert.Equal(1, ctx.Data.GetRecordCount());
        var response = await ctx.DispatchAsync("DELETE", "/api/history", query: new Dictionary<string, string> { ["all"] = "true" });
        Assert.Equal(200, response.Status);
        Assert.Empty(ctx.Data.GetRecords());
        Assert.Equal(0, ctx.Data.GetRecordCount());
        Assert.Equal(0, ctx.Data.GetStatistics().TotalCount);
    }

    [Fact]
    public void Same_timestamp_splits_across_pages_in_reverse_insert_order()
    {
        var rows = Enumerable.Range(1, 4).Select(MakeResult).ToList();
        foreach (var row in rows)
        {
            row.Timestamp = rows[0].Timestamp;
            _data.SaveResult(row);
        }
        Assert.Equal(rows.AsEnumerable().Reverse().Select(r => r.NodeName),
            _data.GetRecords(1, 2).Concat(_data.GetRecords(2, 2)).Select(r => r.NodeName));
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    public void Csv_preserves_fields_and_decimal_points_regardless_of_culture(string culture)
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var row = MakeResult(1);
            row.NodeName = "节点,\"A\"";
            row.TestType = "旧,模式";
            row.DurationSeconds = 1.5;
            Assert.Equal("2026-09-01 12:00:01,\"旧,模式\",\"节点,\"\"A\"\"\",128,101.0,21.0,6,,0.0,0.0,0,1.5,\"QA-ETH\",\"\"",
                HistoryViewModel.FormatCsvRow(row));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void DeleteRecord_ReducesCount_AndRemovesRow()
    {
        for (var i = 0; i < 5; i++)
            _data.SaveResult(MakeResult(i));
        var first = _data.GetRecords(1, 20).First();

        _data.DeleteRecord(first.Id);

        Assert.Equal(4, _data.GetRecordCount());
        Assert.DoesNotContain(_data.GetAllRecords(), r => r.Id == first.Id);
    }

    [Fact]
    public void ClearAllRecords_ResetsCountToZero()
    {
        for (var i = 0; i < 7; i++)
            _data.SaveResult(MakeResult(i));
        Assert.Equal(7, _data.GetRecordCount());

        _data.ClearAllRecords();

        Assert.Equal(0, _data.GetRecordCount());
        Assert.Empty(_data.GetRecords(1, 50));
        Assert.Empty(_data.GetAllRecords());
    }

    [Fact]
    public void RoundTrip_PreservesKeyFields()
    {
        _data.SaveResult(MakeResult(1));
        var loaded = _data.GetRecords(1, 1).Single();

        Assert.Equal("QA节点1", loaded.NodeName);
        Assert.Equal("QA-ETH", loaded.NetworkAdapterName);
        Assert.Equal("下载", loaded.TestType);
        Assert.Equal(101, loaded.DownloadMbps);
        Assert.Equal(121, loaded.PeakMbps);
        Assert.Equal(2000, loaded.BytesDownloaded);
    }

    public void Dispose()
    {
        // DataService 的 SQLite 连接会回到连接池并保持文件句柄；先清池再删目录，
        // 否则临时目录删不掉，测试会在输出目录里留下 -wal/-shm 垃圾。
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _tempDir.Dispose();
    }
}
