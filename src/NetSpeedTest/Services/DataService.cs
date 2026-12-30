using System.Globalization;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Models;
using System.IO;

namespace NetSpeedTest.Services;

/// <summary>
/// SQLite 数据持久化服务
/// </summary>
public class DataService
{
    // 只在数据库和统计缓存都已更新后通知，订阅方自行切换到界面线程。
    public event EventHandler<EventArgs>? HistoryChanged;

    private readonly string _connectionString;
    private readonly object _cacheLock = new();
    private readonly SemaphoreSlim _countGate = new(1, 1);
    private readonly SemaphoreSlim _statsGate = new(1, 1);
    private int? _recordCountCache;
    private SpeedTestStats? _statsCache;
    private double _downloadSumMbps;
    private int _downloadSampleCount;
    private int _recordCountVersion;
    private int _statsVersion;

    /// <summary>
    /// 创建数据服务。<paramref name="dbPath"/> 为空时使用默认用户目录
    /// （<c>%LOCALAPPDATA%\NetSpeedTest\NetSpeedTest.db</c>）；显式传路径时只确保该路径所在目录存在，
    /// 不创建默认用户目录（测试因此不会碰到真实数据）。
    /// </summary>
    public DataService(string? dbPath = null)
    {
        if (string.IsNullOrWhiteSpace(dbPath))
        {
            var dbDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetSpeedTest");
            Directory.CreateDirectory(dbDir);
            dbPath = Path.Combine(dbDir, "NetSpeedTest.db");
        }
        else
        {
            var fullPath = Path.GetFullPath(dbPath);
            var dbDir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dbDir)) Directory.CreateDirectory(dbDir);
            dbPath = fullPath;
        }

        _connectionString = $"Data Source={dbPath};Default Timeout=5";
    }

    /// <summary>
    /// 统一打开连接，并为每个连接设置 busy_timeout，避免与测速写入并发时长时间锁等待。
    /// </summary>
    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000";
        pragma.ExecuteNonQuery();
        return connection;
    }

    // 新建与旧库迁移共用表结构，保证缺测字段的可空性一致。
    private const string RecordColumns = """
            (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Timestamp TEXT NOT NULL,
                DownloadMbps REAL,
                UploadMbps REAL,
                LatencyMs REAL,
                JitterMs REAL,
                PacketLoss REAL,
                NodeName TEXT NOT NULL,
                NetworkAdapterName TEXT NOT NULL,
                BytesDownloaded INTEGER NOT NULL,
                BytesUploaded INTEGER NOT NULL,
                DurationSeconds REAL NOT NULL,
                ThreadCount INTEGER NOT NULL DEFAULT 1,
                PeakMbps REAL NOT NULL DEFAULT 0,
                WanLatencyMs REAL,
                AverageTotalMbps REAL,
                TotalBytes INTEGER NOT NULL DEFAULT 0,
                TestType TEXT NOT NULL DEFAULT '',
                BatchId TEXT,
                ErrorMessage TEXT
            )
            """;

    public void Initialize()
    {
        using var connection = OpenConnection();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode = WAL";
        pragma.ExecuteNonQuery();

        using var cmd1 = connection.CreateCommand();
        cmd1.CommandText = "CREATE TABLE IF NOT EXISTS SpeedTestRecords " + RecordColumns;
        cmd1.ExecuteNonQuery();

        // 自动迁移：兼容旧版本数据库
        MigrateTable(connection);

        using var idxCmd = connection.CreateCommand();
        idxCmd.CommandText = "CREATE INDEX IF NOT EXISTS IX_SpeedTestRecords_Timestamp ON SpeedTestRecords(Timestamp)";
        idxCmd.ExecuteNonQuery();

        // 自定义节点表
        using var cmd2 = connection.CreateCommand();
        cmd2.CommandText = """
            CREATE TABLE IF NOT EXISTS CustomNodes (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                DownloadUrl TEXT NOT NULL,
                UploadUrl TEXT,
                PingHost TEXT,
                ISP TEXT NOT NULL,
                SortOrder INTEGER NOT NULL
            )
            """;
        cmd2.ExecuteNonQuery();
    }

    /// <summary>
    /// 自动迁移：兼容旧版本数据库缺失列，并把历史 NOT NULL 质量字段迁移为真正可空。
    /// </summary>
    private static void MigrateTable(SqliteConnection connection)
    {
        var columns = new Dictionary<string, string>
        {
            ["PeakMbps"] = "ALTER TABLE SpeedTestRecords ADD COLUMN PeakMbps REAL NOT NULL DEFAULT 0",
            ["WanLatencyMs"] = "ALTER TABLE SpeedTestRecords ADD COLUMN WanLatencyMs REAL",
            ["AverageTotalMbps"] = "ALTER TABLE SpeedTestRecords ADD COLUMN AverageTotalMbps REAL",
            ["TotalBytes"] = "ALTER TABLE SpeedTestRecords ADD COLUMN TotalBytes INTEGER NOT NULL DEFAULT 0",
            ["BatchId"] = "ALTER TABLE SpeedTestRecords ADD COLUMN BatchId TEXT",
            ["ErrorMessage"] = "ALTER TABLE SpeedTestRecords ADD COLUMN ErrorMessage TEXT",
            ["TestType"] = "ALTER TABLE SpeedTestRecords ADD COLUMN TestType TEXT NOT NULL DEFAULT ''",
        };

        var existing = ReadTableInfo(connection);

        foreach (var (name, sql) in columns)
        {
            if (!existing.ContainsKey(name))
            {
                using var alter = connection.CreateCommand();
                alter.CommandText = sql;
                try { alter.ExecuteNonQuery(); } catch (Exception ex) { Logger.Log($"Migration failed: {ex.Message}"); }
            }
        }

        existing = ReadTableInfo(connection);
        if (IsNotNull(existing, "LatencyMs") || IsNotNull(existing, "AverageTotalMbps") ||
            IsNotNull(existing, "JitterMs") || IsNotNull(existing, "PacketLoss") ||
            IsNotNull(existing, "DownloadMbps") || IsNotNull(existing, "UploadMbps"))
            RebuildNullableQualityColumns(connection);
    }

    private static Dictionary<string, bool> ReadTableInfo(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA table_info(SpeedTestRecords)";
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result[reader.GetString(1)] = reader.GetInt32(3) != 0;
        return result;
    }

    private static bool IsNotNull(IReadOnlyDictionary<string, bool> columns, string name) =>
        columns.TryGetValue(name, out var notNull) && notNull;

    private static void RebuildNullableQualityColumns(SqliteConnection connection)
    {
        using var tx = connection.BeginTransaction();
        var schemaObjects = new List<string>();
        using (var indexQuery = connection.CreateCommand())
        {
            indexQuery.Transaction = tx;
            indexQuery.CommandText = "SELECT sql FROM sqlite_master WHERE type IN ('index', 'trigger') AND tbl_name = 'SpeedTestRecords' AND sql IS NOT NULL";
            using var reader = indexQuery.ExecuteReader();
            while (reader.Read()) schemaObjects.Add(reader.GetString(0));
        }

        try
        {
            using var create = connection.CreateCommand();
            create.Transaction = tx;
            create.CommandText = "CREATE TABLE SpeedTestRecords_new " + RecordColumns;
            create.ExecuteNonQuery();

            using var copy = connection.CreateCommand();
            copy.Transaction = tx;
            copy.CommandText = """
                INSERT INTO SpeedTestRecords_new
                    (Id, Timestamp, DownloadMbps, UploadMbps, LatencyMs, JitterMs, PacketLoss,
                     NodeName, NetworkAdapterName, BytesDownloaded, BytesUploaded, DurationSeconds,
                     ThreadCount, PeakMbps, WanLatencyMs, AverageTotalMbps, TotalBytes, TestType,
                     BatchId, ErrorMessage)
                SELECT Id, Timestamp, DownloadMbps, UploadMbps, LatencyMs, JitterMs, PacketLoss,
                       NodeName, NetworkAdapterName, BytesDownloaded, BytesUploaded, DurationSeconds,
                       ThreadCount, PeakMbps, WanLatencyMs, AverageTotalMbps, TotalBytes, TestType,
                       BatchId, ErrorMessage
                FROM SpeedTestRecords
                """;
            copy.ExecuteNonQuery();

            // sqlite_sequence.name 没有唯一约束，INSERT OR REPLACE 会追加重复行。
            // 在旧表仍存在时保留已分配过的最大编号，即使对应记录已被删除。
            using var sequence = connection.CreateCommand();
            sequence.Transaction = tx;
            sequence.CommandText = """
                UPDATE sqlite_sequence
                SET seq = MAX(seq, (SELECT COALESCE(MAX(seq), 0) FROM sqlite_sequence WHERE name = 'SpeedTestRecords'))
                WHERE name = 'SpeedTestRecords_new'
                """;
            sequence.ExecuteNonQuery();

            using var drop = connection.CreateCommand();
            drop.Transaction = tx;
            drop.CommandText = "DROP TABLE SpeedTestRecords";
            drop.ExecuteNonQuery();

            using var rename = connection.CreateCommand();
            rename.Transaction = tx;
            rename.CommandText = "ALTER TABLE SpeedTestRecords_new RENAME TO SpeedTestRecords";
            rename.ExecuteNonQuery();

            foreach (var sql in schemaObjects)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = tx;
                restore.CommandText = sql;
                restore.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch
        {
            try { tx.Rollback(); } catch { }
            throw;
        }
    }

    public void SaveResult(SpeedTestResult result) => SaveResults([result]);

    /// <summary>一次测速只提交一次，读取方不会看到部分网卡的结果。</summary>
    internal void SaveResults(IReadOnlyList<SpeedTestResult> rows)
    {
        if (rows.Count == 0) return;
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();
        foreach (var row in rows)
            InsertRecord(connection, transaction, row);

        // 提交和更新缓存之间不能插入一次冷查询，否则可能重复计数。
        lock (_cacheLock)
        {
            transaction.Commit();
            foreach (var row in rows)
                UpdateCachesAfterInsertLocked(row);
        }
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void InsertRecord(SqliteConnection connection, SqliteTransaction transaction, SpeedTestResult result)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO SpeedTestRecords (Timestamp, DownloadMbps, UploadMbps, LatencyMs, JitterMs,
                PacketLoss, NodeName, NetworkAdapterName, BytesDownloaded, BytesUploaded, DurationSeconds, ThreadCount, PeakMbps,
                WanLatencyMs, AverageTotalMbps, TotalBytes, TestType, BatchId, ErrorMessage)
            VALUES (@ts, @dl, @ul, @lat, @jit, @pl, @nn, @na, @bd, @bu, @dur, @tc, @pk, @wl, @at, @tb, @tt, @bid, @err)
            """;

        cmd.Parameters.AddWithValue("@ts", result.Timestamp.ToString("o"));
        cmd.Parameters.AddWithValue("@dl", (object?)result.DownloadMbps ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@ul", (object?)result.UploadMbps ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@lat", result.LatencyMs is > 0 ? result.LatencyMs.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@jit", (object?)result.JitterMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@pl", (object?)result.PacketLoss ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@nn", result.NodeName);
        cmd.Parameters.AddWithValue("@na", result.NetworkAdapterName);
        cmd.Parameters.AddWithValue("@bd", result.BytesDownloaded);
        cmd.Parameters.AddWithValue("@bu", result.BytesUploaded);
        cmd.Parameters.AddWithValue("@dur", result.DurationSeconds);
        cmd.Parameters.AddWithValue("@tc", result.ThreadCount);
        cmd.Parameters.AddWithValue("@pk", result.PeakMbps);
        cmd.Parameters.AddWithValue("@wl", (object?)result.WanLatencyMs ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@at", (object?)result.AverageTotalMbps ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@tb", result.TotalBytes);
        cmd.Parameters.AddWithValue("@tt", result.TestType);
        cmd.Parameters.AddWithValue("@bid", (object?)result.BatchId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@err", (object?)result.ErrorMessage ?? DBNull.Value);

        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 分页获取测速记录
    /// </summary>
    public List<SpeedTestResult> GetRecords(int page = 1, int pageSize = 20) =>
        ReadRecords(pageSize, (page - 1L) * pageSize).ToList();

    // SQLite 的 LIMIT -1 不限行数。用同一个读取器遍历快照，跳过损坏行后仍能继续读取。
    internal IEnumerable<SpeedTestResult> EnumerateAllRecords() => ReadRecords(-1, 0);

    private IEnumerable<SpeedTestResult> ReadRecords(int limit, long offset)
    {
        using var connection = OpenConnection();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Timestamp, DownloadMbps, UploadMbps, LatencyMs, JitterMs, PacketLoss,
                   NodeName, NetworkAdapterName, BytesDownloaded, BytesUploaded, DurationSeconds, ThreadCount, PeakMbps,
                   WanLatencyMs, AverageTotalMbps, TotalBytes, TestType, BatchId, ErrorMessage
            FROM SpeedTestRecords
            ORDER BY Timestamp DESC, Id DESC
            LIMIT @limit OFFSET @offset
            """;
        cmd.Parameters.AddWithValue("@limit", limit);
        cmd.Parameters.AddWithValue("@offset", offset);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            SpeedTestResult record;
            try
            {
                int threadCount = reader.IsDBNull(12) ? 1 : reader.GetInt32(12);
                double peakMbps = reader.IsDBNull(13) ? 0 : reader.GetDouble(13);
                string testType = reader.IsDBNull(17) ? "" : reader.GetString(17);

                record = new SpeedTestResult
                {
                    Id = reader.GetInt32(0),
                    Timestamp = DateTime.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    DownloadMbps = reader.IsDBNull(2) ? null : reader.GetDouble(2),
                    UploadMbps = reader.IsDBNull(3) ? null : reader.GetDouble(3),
                    // 旧库以 0 表示延迟探测没有响应，不能把占位值显示为实测延迟。
                    LatencyMs = reader.IsDBNull(4) || reader.GetDouble(4) <= 0 ? null : reader.GetDouble(4),
                    JitterMs = reader.IsDBNull(5) ? null : reader.GetDouble(5),
                    PacketLoss = reader.IsDBNull(6) ? null : reader.GetDouble(6),
                    NodeName = reader.GetString(7),
                    NetworkAdapterName = reader.GetString(8),
                    BytesDownloaded = reader.GetInt64(9),
                    BytesUploaded = reader.GetInt64(10),
                    DurationSeconds = reader.GetDouble(11),
                    ThreadCount = threadCount,
                    PeakMbps = peakMbps,
                    WanLatencyMs = reader.IsDBNull(14) ? null : reader.GetDouble(14),
                    AverageTotalMbps = reader.IsDBNull(15) ? null : reader.GetDouble(15),
                    TotalBytes = reader.GetInt64(16),
                    TestType = testType,
                    BatchId = reader.IsDBNull(18) ? null : reader.GetString(18),
                    ErrorMessage = reader.IsDBNull(19) ? null : reader.GetString(19),
                };
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
            {
                Logger.Log($"Record read failed: {ex.Message}");
                continue;
            }

            yield return record;
        }
    }

    /// <summary>
    /// 删除测速记录
    /// </summary>
    public void DeleteRecord(int id)
    {
        using var connection = OpenConnection();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM SpeedTestRecords WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        var affected = cmd.ExecuteNonQuery();
        if (affected <= 0) return;

        lock (_cacheLock)
        {
            _recordCountVersion++;
            _statsVersion++;

            if (_recordCountCache is int cachedCount)
                _recordCountCache = Math.Max(0, cachedCount - 1);

            InvalidateStatisticsCacheLocked();
        }
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearAllRecords()
    {
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM SpeedTestRecords";
        cmd.ExecuteNonQuery();

        lock (_cacheLock)
        {
            _recordCountVersion++;
            _statsVersion++;
            _recordCountCache = 0;
            _statsCache = new SpeedTestStats();
            _downloadSumMbps = 0;
            _downloadSampleCount = 0;
        }
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 获取测速记录总数（带内存缓存与 single-flight）。
    /// </summary>
    public int GetRecordCount()
    {
        lock (_cacheLock)
        {
            if (_recordCountCache is int cachedCount)
                return cachedCount;
        }

        _countGate.Wait();
        try
        {
            lock (_cacheLock)
            {
                if (_recordCountCache is int cachedCount)
                    return cachedCount;
            }

            var version = Volatile.Read(ref _recordCountVersion);
            using var connection = OpenConnection();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM SpeedTestRecords";
            var count = Convert.ToInt32(cmd.ExecuteScalar() ?? 0);

            lock (_cacheLock)
            {
                if (version == _recordCountVersion)
                    _recordCountCache = count;
            }

            return count;
        }
        finally
        {
            _countGate.Release();
        }
    }

    /// <summary>
    /// 获取历史记录统计（带内存缓存与 single-flight）。
    /// </summary>
    public SpeedTestStats GetStatistics()
    {
        lock (_cacheLock)
        {
            if (_statsCache != null)
                return CloneStats(_statsCache);
        }

        _statsGate.Wait();
        try
        {
            var lastStats = new SpeedTestStats();

            for (var attempt = 0; attempt < 2; attempt++)
            {
                int version;
                lock (_cacheLock)
                {
                    if (_statsCache != null)
                        return CloneStats(_statsCache);

                    version = _statsVersion;
                }

                var stats = ReadStatisticsFromDatabase(out var downloadSum, out var downloadSampleCount);
                lastStats = stats;

                lock (_cacheLock)
                {
                    if (version == _statsVersion)
                    {
                        _statsCache = stats;
                        _downloadSumMbps = downloadSum;
                        _downloadSampleCount = downloadSampleCount;
                        return CloneStats(stats);
                    }
                }
            }

            return CloneStats(lastStats);
        }
        finally
        {
            _statsGate.Release();
        }
    }

    private SpeedTestStats ReadStatisticsFromDatabase(out double downloadSum, out int downloadSampleCount)
    {
        try
        {
            using var connection = OpenConnection();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT COUNT(*), MAX(DownloadMbps), MAX(UploadMbps), AVG(DownloadMbps), MIN(CASE WHEN LatencyMs > 0 THEN LatencyMs END),
                       COALESCE(SUM(DownloadMbps), 0), COUNT(DownloadMbps)
                FROM SpeedTestRecords
                """;
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                downloadSum = reader.IsDBNull(5) ? 0 : reader.GetDouble(5);
                downloadSampleCount = reader.IsDBNull(6) ? 0 : Convert.ToInt32(reader.GetInt64(6));
                return new SpeedTestStats
                {
                    TotalCount = reader.GetInt32(0),
                    MaxDownloadMbps = reader.IsDBNull(1) ? null : reader.GetDouble(1),
                    MaxUploadMbps = reader.IsDBNull(2) ? null : reader.GetDouble(2),
                    AvgDownloadMbps = reader.IsDBNull(3) ? null : reader.GetDouble(3),
                    MinLatencyMs = reader.IsDBNull(4) ? null : reader.GetDouble(4)
                };
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"GetStatistics failed: {ex.Message}");
            throw;
        }

        downloadSum = 0;
        downloadSampleCount = 0;
        return new SpeedTestStats();
    }

    private void UpdateCachesAfterInsertLocked(SpeedTestResult result)
    {
        _recordCountVersion++;
        _statsVersion++;

        if (_recordCountCache is int cachedCount)
            _recordCountCache = cachedCount + 1;

        if (_statsCache == null) return;

        var stats = _statsCache;
        stats.TotalCount++;

        if (TryGetFinite(result.DownloadMbps, out var downloadMbps))
        {
            if (!stats.MaxDownloadMbps.HasValue || downloadMbps > stats.MaxDownloadMbps.Value)
                stats.MaxDownloadMbps = downloadMbps;

            _downloadSumMbps += downloadMbps;
            _downloadSampleCount++;
            stats.AvgDownloadMbps = _downloadSampleCount > 0
                ? _downloadSumMbps / _downloadSampleCount
                : null;
        }

        if (TryGetFinite(result.UploadMbps, out var uploadMbps)
            && (!stats.MaxUploadMbps.HasValue || uploadMbps > stats.MaxUploadMbps.Value))
        {
            stats.MaxUploadMbps = uploadMbps;
        }

        if (result.LatencyMs is > 0 && (!stats.MinLatencyMs.HasValue || result.LatencyMs < stats.MinLatencyMs.Value))
        {
            stats.MinLatencyMs = result.LatencyMs;
        }
    }

    private void InvalidateStatisticsCacheLocked()
    {
        _statsCache = null;
        _downloadSumMbps = 0;
        _downloadSampleCount = 0;
    }

    private static bool TryGetFinite(double? value, out double result)
    {
        if (value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value))
        {
            result = value.Value;
            return true;
        }

        result = 0;
        return false;
    }

    private static SpeedTestStats CloneStats(SpeedTestStats stats) => new()
    {
        TotalCount = stats.TotalCount,
        MaxDownloadMbps = stats.MaxDownloadMbps,
        MaxUploadMbps = stats.MaxUploadMbps,
        AvgDownloadMbps = stats.AvgDownloadMbps,
        MinLatencyMs = stats.MinLatencyMs
    };

    public List<SpeedTestResult> GetAllRecords()
    {
        return EnumerateAllRecords().ToList();
    }
}
