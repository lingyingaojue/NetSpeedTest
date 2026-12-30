using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Services;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class HistoryExportTests
{
    private static SqliteConnection OpenWithSampleRows(WebApiTestContext ctx)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(ctx.Temp.Path, "api.db"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE ids(i) AS (VALUES(1) UNION ALL SELECT i + 1 FROM ids WHERE i < 1003)
            INSERT INTO SpeedTestRecords
              (Timestamp, NodeName, NetworkAdapterName, BytesDownloaded, BytesUploaded, DurationSeconds, TotalBytes, TestType)
            SELECT '2026-01-01T12:34:56.0000000', '节点' || i, 'a,b', i, i, 5, 2 * i, '下载' FROM ids;
            """;
        command.ExecuteNonQuery();
        return db;
    }

    [Fact]
    public void Export_reader_keeps_one_snapshot_during_a_concurrent_history_change()
    {
        using var ctx = new WebApiTestContext();
        using var db = OpenWithSampleRows(ctx);
        using var rows = ctx.Data.EnumerateAllRecords().GetEnumerator();
        Assert.True(rows.MoveNext());
        Assert.Equal(1003, rows.Current.Id);
        ctx.Data.DeleteRecord(1);
        int remaining = 0;
        while (rows.MoveNext())
        {
            remaining++;
            Assert.Equal(1003 - remaining, rows.Current.Id);
        }
        Assert.Equal(1002, remaining);
        Assert.Equal(1002, ctx.Data.GetRecordCount());
    }

    [Fact]
    public void A_full_page_of_unreadable_rows_does_not_end_the_export()
    {
        using var ctx = new WebApiTestContext();
        using var db = OpenWithSampleRows(ctx);
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE SpeedTestRecords SET Timestamp='invalid' WHERE Id > 503";
        command.ExecuteNonQuery();
        var file = Path.Combine(ctx.Temp.Path, "history.csv");
        Assert.Equal(503, HistoryViewModel.WriteCsv(ctx.Data, file));
        var rows = File.ReadAllLines(file);
        Assert.Equal(504, rows.Length);
        Assert.Contains("\"节点503\"", rows[1]);
        Assert.Contains("\"节点1\"", rows[^1]);
    }

    [Fact]
    public void Empty_export_replaces_existing_contents_with_header_only()
    {
        using var ctx = new WebApiTestContext();
        var file = Path.Combine(ctx.Temp.Path, "empty.csv");
        File.WriteAllText(file, "old data");
        Assert.Equal(0, HistoryViewModel.WriteCsv(ctx.Data, file));
        Assert.StartsWith("Time,Type,Profile,", Assert.Single(File.ReadAllLines(file)));
    }

    [Fact]
    public void A_locked_destination_is_not_damaged_and_the_temporary_file_is_removed()
    {
        using var ctx = new WebApiTestContext();
        var folder = Directory.CreateDirectory(Path.Combine(ctx.Temp.Path, "export")).FullName;
        var file = Path.Combine(folder, "history.csv");
        File.WriteAllText(file, "old data");
        using (File.OpenRead(file))
        {
            var error = Record.Exception(() => HistoryViewModel.WriteCsv(ctx.Data, file));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        }
        Assert.Equal("old data", File.ReadAllText(file));
        Assert.Equal(file, Assert.Single(Directory.EnumerateFiles(folder)));
    }

    [Fact]
    public void A_read_error_keeps_the_previous_export_and_leaves_no_partial_file()
    {
        using var ctx = new WebApiTestContext();
        var folder = Directory.CreateDirectory(Path.Combine(ctx.Temp.Path, "export")).FullName;
        var file = Path.Combine(folder, "history.csv");
        File.WriteAllText(file, "old data");
        var uninitialized = new DataService(Path.Combine(ctx.Temp.Path, "uninitialized.db"));
        Assert.Throws<SqliteException>(() => HistoryViewModel.WriteCsv(uninitialized, file));
        Assert.Equal("old data", File.ReadAllText(file));
        Assert.Equal(file, Assert.Single(Directory.EnumerateFiles(folder)));
    }

    [Fact]
    public void One_unreadable_record_does_not_hide_other_pages_in_a_csv_export()
    {
        using var ctx = new WebApiTestContext();
        using var db = OpenWithSampleRows(ctx);
        using var command = db.CreateCommand();
        command.CommandText = "UPDATE SpeedTestRecords SET Timestamp='invalid' WHERE Id = 998";
        command.ExecuteNonQuery();
        var file = Path.Combine(ctx.Temp.Path, "history.csv");
        var count = HistoryViewModel.WriteCsv(ctx.Data, file);
        Assert.Equal(1002, count);
        var rows = File.ReadAllLines(file);
        Assert.Equal(count + 1, rows.Length);
        Assert.StartsWith("Time,Type,Profile,", rows[0]);
        Assert.Contains("\"节点1003\"", rows[1]);
        Assert.Contains("\"节点1\"", rows[^1]);
        Assert.DoesNotContain(rows, row => row.Contains("\"节点998\""));
        Assert.Equal(count, rows.Skip(1).Distinct().Count());
        Assert.All(rows.Skip(1), row => Assert.Contains("\"a,b\"", row));
        Assert.True(File.ReadAllBytes(file).AsSpan().StartsWith(Encoding.UTF8.Preamble));
    }
}
