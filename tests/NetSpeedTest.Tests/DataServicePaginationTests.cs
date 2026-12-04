using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// QA 补充：SQLite 历史记录的建表、写入、分页、计数、删除与清空。
/// 使用临时数据库（反射替换连接串），不污染用户真实 %LOCALAPPDATA% 数据库。
/// 临时目录经 <see cref="TestPaths"/> 获取：%TEMP% 不可写时自动降级，不再挑环境。
/// 对应风险 RM-DATA-013。
/// </summary>
public sealed class DataServicePaginationTests : IDisposable
{
    private readonly TempDirectory _tempDir;
    private readonly string _dbPath;
    private readonly DataService _data;

    public DataServicePaginationTests()
    {
        _tempDir = TestPaths.CreateTempDirectory("nst-qa-");
        _dbPath = Path.Combine(_tempDir.Path, "history.db");
        _data = new DataService();

        var field = typeof(DataService).GetField("_connectionString", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        field!.SetValue(_data, $"Data Source={_dbPath};Default Timeout=5");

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
