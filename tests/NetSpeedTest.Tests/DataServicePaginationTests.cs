using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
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
            row.AverageTotalMbps = 0;
            Assert.Equal("2026-09-01 12:00:01,\"旧,模式\",\"节点,\"\"A\"\"\",128,101.0,21.0,6,,0.0,0.0,0,1.5,\"QA-ETH\",\"\"",
                HistoryViewModel.FormatCsvRow(row));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }

    [Fact]
    public void Failed_adapter_write_rolls_back_the_entire_batch_and_retains_cached_statistics()
    {
        _data.SaveResult(MakeResult(1));
        Assert.Equal(1, _data.GetRecordCount());
        Assert.Equal(101, _data.GetStatistics().AvgDownloadMbps);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(_tempDir.Path, "history.db"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER reject_one BEFORE INSERT ON SpeedTestRecords
            WHEN NEW.NetworkAdapterName = 'offline'
            BEGIN SELECT RAISE(ABORT, 'write failed'); END;
            """;
        command.ExecuteNonQuery();
        var rows = new[] { MakeResult(2), MakeResult(3), MakeResult(4) };
        rows[1].NetworkAdapterName = "offline";
        int notifications = 0;
        _data.HistoryChanged += (_, _) => notifications++;
        Assert.Throws<SqliteException>(() => _data.SaveResults(rows));
        Assert.Equal(1, Assert.Single(_data.GetRecords()).Id);
        Assert.Equal(1, _data.GetRecordCount());
        Assert.Equal(101, _data.GetStatistics().AvgDownloadMbps);
        Assert.Equal(0, notifications);
        command.CommandText = "DROP TRIGGER reject_one";
        command.ExecuteNonQuery();
        _data.SaveResults(rows);
        Assert.Equal(1, notifications);
        Assert.Equal(4, _data.GetRecordCount());
        Assert.Equal(102.5, _data.GetStatistics().AvgDownloadMbps);
        Assert.Equal(4, _data.GetStatistics().TotalCount);
    }

    [Fact]
    public void A_batch_notifies_readers_once_with_every_adapter_and_statistics_committed()
    {
        var snapshots = new List<(int Total, int Stats, int Rows)>();
        _data.HistoryChanged += (_, _) =>
            snapshots.Add((_data.GetRecordCount(), _data.GetStatistics().TotalCount, _data.GetRecords().Count));
        _data.SaveResults([]);
        Assert.Empty(snapshots);
        var rows = new[] { MakeResult(1), MakeResult(2), MakeResult(3) };
        foreach (var row in rows)
        {
            row.Timestamp = rows[0].Timestamp;
            row.BatchId = "qa-batch";
        }
        _data.SaveResults(rows);
        Assert.Equal((3, 3, 3), Assert.Single(snapshots));
        Assert.Equal(rows.Reverse().Select(r => r.NodeName), _data.GetRecords().Select(r => r.NodeName));
        Assert.All(_data.GetRecords(), r => Assert.Equal("qa-batch", r.BatchId));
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

    [Fact]
    public void Missing_measurements_do_not_create_zero_latency_or_speed_in_history_statistics_or_csv()
    {
        _data.SaveResult(MakeResult(1));
        Assert.Equal(6d, _data.GetStatistics().MinLatencyMs);
        _data.SaveResult(new SpeedTestResult { LatencyMs = 0, ErrorMessage = "offline" });
        Assert.Equal(6d, _data.GetStatistics().MinLatencyMs);
        var reopened = new DataService(Path.Combine(_tempDir.Path, "history.db"));
        Assert.Equal(6d, reopened.GetStatistics().MinLatencyMs);
        var failed = reopened.GetRecords().Single(r => r.ErrorMessage == "offline");
        Assert.Null(failed.LatencyMs);
        Assert.Null(failed.AverageTotalMbps);
        Assert.All(HistoryViewModel.FormatCsvRow(failed).Split(',')[4..10], value => Assert.Empty(value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Initialize_migrates_legacy_quality_columns_without_reusing_deleted_ids(bool clearRows)
    {
        var path = Path.Combine(_tempDir.Path, "legacy.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE SpeedTestRecords (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Timestamp TEXT NOT NULL,
                    DownloadMbps REAL,
                    UploadMbps REAL,
                    LatencyMs REAL NOT NULL,
                    JitterMs REAL NOT NULL,
                    PacketLoss REAL NOT NULL,
                    NodeName TEXT NOT NULL,
                    NetworkAdapterName TEXT NOT NULL,
                    BytesDownloaded INTEGER NOT NULL,
                    BytesUploaded INTEGER NOT NULL,
                    DurationSeconds REAL NOT NULL,
                    ThreadCount INTEGER NOT NULL DEFAULT 1
                );
                INSERT INTO SpeedTestRecords
                    (Timestamp, DownloadMbps, UploadMbps, LatencyMs, JitterMs, PacketLoss,
                     NodeName, NetworkAdapterName, BytesDownloaded, BytesUploaded, DurationSeconds, ThreadCount)
                VALUES ('2026-09-01T12:00:00.0000000+08:00', 100, NULL, 5, 0, 0,
                        'legacy', 'old-nic', 10, 20, 30, 4);
                INSERT INTO SpeedTestRecords (Id, Timestamp, LatencyMs, JitterMs, PacketLoss, NodeName,
                    NetworkAdapterName, BytesDownloaded, BytesUploaded, DurationSeconds)
                VALUES (83, '2026-09-01', 0, 0, 0, 'removed', 'old-nic', 0, 0, 1);
                DELETE FROM SpeedTestRecords WHERE Id = 83 OR @clear;
                CREATE INDEX IX_Legacy_Node ON SpeedTestRecords(NodeName);
                CREATE TABLE InsertLog (RowId INTEGER);
                CREATE TRIGGER TR_Legacy_Insert AFTER INSERT ON SpeedTestRecords
                BEGIN INSERT INTO InsertLog VALUES (NEW.Id); END;
                """;
            command.Parameters.AddWithValue("@clear", clearRows);
            command.ExecuteNonQuery();
        }

        var migrated = new DataService(path);
        migrated.Initialize();
        migrated.Initialize();

        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA table_info(SpeedTestRecords)";
            using var reader = command.ExecuteReader();
            var nullability = new Dictionary<string, int>();
            while (reader.Read())
            {
                var name = reader.GetString(1);
                if (name is "JitterMs" or "PacketLoss") nullability[name] = reader.GetInt32(3);
            }
            Assert.Equal(0, nullability["JitterMs"]);
            Assert.Equal(0, nullability["PacketLoss"]);

            using var indexCommand = connection.CreateCommand();
            indexCommand.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_Legacy_Node'";
            Assert.Equal(1L, (long)indexCommand.ExecuteScalar()!);
            indexCommand.CommandText = "SELECT COUNT(*) FROM sqlite_sequence WHERE name = 'SpeedTestRecords'";
            Assert.Equal(1L, (long)indexCommand.ExecuteScalar()!);
        }

        if (clearRows) Assert.Empty(migrated.GetRecords());
        else
        {
            var old = Assert.Single(migrated.GetRecords());
            Assert.Equal(1, old.Id);
            Assert.Equal("legacy", old.NodeName);
            Assert.Equal(0d, old.JitterMs);
            Assert.Equal(0d, old.PacketLoss);
        }

        migrated.SaveResult(new SpeedTestResult
        {
            Timestamp = DateTime.Now,
            NodeName = "new",
            NetworkAdapterName = "new-nic",
            LatencyMs = 0,
            JitterMs = null,
            PacketLoss = null,
            DurationSeconds = 1
        });
        var current = migrated.GetAllRecords().Single(r => r.NodeName == "new");
        Assert.Equal(84, current.Id);
        Assert.Null(current.LatencyMs);
        Assert.Null(current.AverageTotalMbps);
        Assert.Null(current.JitterMs);
        Assert.Null(current.PacketLoss);
        using var check = new SqliteConnection($"Data Source={path}");
        check.Open();
        using var log = check.CreateCommand();
        log.CommandText = "SELECT RowId FROM InsertLog";
        Assert.Equal(84L, (long)log.ExecuteScalar()!);
    }

    public void Dispose()
    {
        // DataService 的 SQLite 连接会回到连接池并保持文件句柄；先清池再删目录，
        // 否则临时目录删不掉，测试会在输出目录里留下 -wal/-shm 垃圾。
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _tempDir.Dispose();
    }
}
