using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// 启动数据目录容错：全部在 TestPaths 临时目录用真实文件系统/真实 SQLite/真实探针验证，绝不触碰真实 %LOCALAPPDATA%。
/// 默认根或便携根“不可写”通过注入探针结果模拟；生产 SqliteStartupProbe 在真实临时目录的读写成功/清理另行实跑。
/// </summary>
public class StartupDataDirectoryTests
{
    private const string SimulatedDefaultFailure = "模拟 SQLITE_CANTOPEN：系统数据目录不可写";
    private const string NoticeCopiedPhrase = "系统数据目录当前无法写入，已改用程序旁的便携数据副本，原有历史/设置已复制保留，原数据未改动";
    private static readonly string[] ConfigNames = { "appsettings.json", "web.json", "theme.json", "language.json" };

    [Fact]
    public void Real_sqlite_probe_succeeds_in_writable_temp_directory_and_leaves_no_probe_files()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-probe-");
        var directory = Path.Combine(temp.Path, "nested", "data-root");

        var first = SqliteStartupProbe.ProbeDirectory(directory);
        var second = SqliteStartupProbe.ProbeDirectory(directory);

        Assert.True(first.Success, first.ErrorMessage);
        Assert.True(second.Success, second.ErrorMessage);
        Assert.True(Directory.Exists(directory));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory)); // 探针库及 -wal/-shm 全部清理，不留正式 DB。
    }

    [Fact]
    public void Real_sqlite_probe_reports_failure_when_target_cannot_be_used_as_directory()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-probe-blocked-");
        var fileBlockingDirectory = Path.Combine(temp.Path, "data");
        File.WriteAllText(fileBlockingDirectory, "not a directory");

        var result = SqliteStartupProbe.ProbeDirectory(fileBlockingDirectory);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Equal("not a directory", File.ReadAllText(fileBlockingDirectory));
    }

    [Fact]
    public void Default_directory_passing_real_probe_is_used_as_is_without_portable_data_marker_or_copy()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-default-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);

        var result = StartupDataDirectory.Prepare(CreateOptions(defaultRoot, programDir));

        Assert.Equal(StartupDataDirectoryKind.SystemDefault, result.Kind);
        Assert.False(result.UsesPortableData);
        Assert.False(result.ShouldNotifyUser);
        Assert.Null(result.UserNotice);
        Assert.Equal(Path.GetFullPath(defaultRoot), result.RootDirectory);
        Assert.True(Directory.Exists(defaultRoot)); // 探针真实创建了默认目录。
        Assert.Empty(Directory.EnumerateFileSystemEntries(defaultRoot)); // 探针库/侧车清理干净，未生成正式数据库或副本。
        Assert.False(Directory.Exists(Path.Combine(programDir, StartupDataDirectory.PortableDirectoryName)));
        Assert.False(File.Exists(Path.Combine(programDir, StartupDataDirectory.MarkerFileName)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(programDir));
    }

    [Fact]
    public void Default_probe_failure_copies_healthy_database_and_all_configs_verifies_them_and_writes_marker()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-fallback-");
        var defaultRoot = Path.Combine(temp.Path, "系统数据");
        var programDir = Path.Combine(temp.Path, "程序");
        Directory.CreateDirectory(programDir);
        SeedSource(defaultRoot, historyRecords: 140, profiles: 1);
        var before = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames.Append("appsettings.json").Append("web.json").Append("theme.json").Append("language.json").Distinct().ToArray());
        var createdAt = new DateTime(2026, 12, 26, 6, 30, 0, DateTimeKind.Utc);

        var result = StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot,
            programDir,
            probe: FailDefaultUseRealPortable(defaultRoot),
            now: createdAt));

        var portableRoot = Path.Combine(programDir, "data");
        var markerPath = Path.Combine(programDir, ".portable-data");
        Assert.Equal(StartupDataDirectoryKind.PortableFallbackCopied, result.Kind);
        Assert.True(result.UsesPortableData);
        Assert.True(result.ShouldNotifyUser);
        Assert.Equal(Path.GetFullPath(defaultRoot), result.DefaultRootDirectory);
        Assert.Equal(portableRoot, result.RootDirectory);
        Assert.Equal(portableRoot, result.PortableRootDirectory);
        Assert.Equal(markerPath, result.MarkerPath);
        Assert.Contains(NoticeCopiedPhrase, result.UserNotice);
        Assert.Contains(portableRoot, result.UserNotice);

        // 便携根：五类文件齐全、无暂存/临时残留；配置文件内容哈希与源一致，DB 真实计数一致且 integrity/quick_check 通过。
        Assert.Equal(new[] { "appsettings.json", "language.json", "NetSpeedTest.db", "theme.json", "web.json" },
            Directory.GetFiles(portableRoot).Select(Path.GetFileName).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.Empty(Directory.GetDirectories(portableRoot));
        foreach (var config in ConfigNames)
        {
            var source = Path.Combine(defaultRoot, config);
            var destination = Path.Combine(portableRoot, config);
            Assert.Equal(Sha256(source), Sha256(destination));
            Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(destination));
        }
        var portableSnapshot = SqliteDatabaseInspector.InspectImmutable(Path.Combine(portableRoot, "NetSpeedTest.db"));
        Assert.Equal(new DatabaseSnapshot(140, 1), portableSnapshot);
        Assert.False(File.Exists(Path.Combine(portableRoot, "NetSpeedTest.db-wal")));
        Assert.False(File.Exists(Path.Combine(portableRoot, "NetSpeedTest.db-shm")));

        // 标记：原子最终文件存在、无临时标记；JSON mode/source/createdAtUtc/计数字段正确。
        Assert.True(File.Exists(markerPath));
        Assert.Empty(Directory.GetFiles(programDir, "*.tmp-*"));
        using (var doc = JsonDocument.Parse(File.ReadAllText(markerPath)))
        {
            var root = doc.RootElement;
            Assert.Equal("portable-copy", root.GetProperty("mode").GetString());
            Assert.Equal(Path.GetFullPath(defaultRoot), root.GetProperty("source").GetString());
            Assert.Equal(createdAt.ToString("O", CultureInfo.InvariantCulture), root.GetProperty("createdAtUtc").GetString());
            Assert.Equal(140, root.GetProperty("historyRecords").GetInt64());
            Assert.Equal(1, root.GetProperty("profileCount").GetInt64());
        }

        // 原目录（只读复制/校验）：五个文件的 SHA-256、长度、LastWriteTimeUtc 均未变化，且未多出任何探针/配置/DB 文件。
        AssertUnchanged(defaultRoot, before);
        Assert.Equal(new[] { "appsettings.json", "language.json", "NetSpeedTest.db", "theme.json", "web.json" },
            Directory.GetFiles(defaultRoot).Select(Path.GetFileName).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.Empty(Directory.GetDirectories(defaultRoot));
    }

    [Fact]
    public void Second_prepare_with_marker_stays_on_portable_root_without_probe_recopy_or_notice()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-second-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        SeedSource(defaultRoot, historyRecords: 3, profiles: 2);
        var first = StartupDataDirectory.Prepare(CreateOptions(defaultRoot, programDir, probe: FailDefaultUseRealPortable(defaultRoot)));
        Assert.Equal(StartupDataDirectoryKind.PortableFallbackCopied, first.Kind);
        Assert.True(first.ShouldNotifyUser);
        var portableRoot = Path.Combine(programDir, "data");
        var portableDb = Path.Combine(portableRoot, "NetSpeedTest.db");
        var markerPath = first.MarkerPath;

        // 模拟应用切到便携库后正常新增一条历史；再次启动必须固定同一副本，不得重拷回 3 条。
        ExecuteSql(portableDb, "INSERT INTO SpeedTestRecords (Timestamp) VALUES ('2026-12-26T07:00:00Z');");
        var markerBefore = FileState(markerPath);
        var sourceBefore = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames);
        var portableBefore = Snapshot(portableRoot, "NetSpeedTest.db", ConfigNames);
        var probeCalls = 0;

        var second = StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot,
            programDir,
            probe: _ => { probeCalls++; return DirectoryProbeResult.Failed("已有标记时不应调用探针"); },
            copyFile: (_, _) => throw new InvalidOperationException("已有标记时不应重拷文件")));

        Assert.Equal(0, probeCalls);
        Assert.Equal(StartupDataDirectoryKind.PortableExisting, second.Kind);
        Assert.Equal(portableRoot, second.RootDirectory);
        Assert.False(second.ShouldNotifyUser);
        Assert.Null(second.UserNotice);
        Assert.Equal(4, SqliteDatabaseInspector.InspectImmutable(portableDb).HistoryRecords);
        Assert.Equal(FileState(markerPath), markerBefore);
        AssertUnchanged(defaultRoot, sourceBefore);
        AssertUnchanged(portableRoot, portableBefore);
    }

    [Fact]
    public void Existing_marker_takes_priority_and_never_probes_or_touches_default_directory()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-marker-priority-");
        var defaultRoot = Path.Combine(temp.Path, "system-data-that-must-not-be-used");
        var programDir = Path.Combine(temp.Path, "program");
        var portableRoot = Path.Combine(programDir, "data");
        Directory.CreateDirectory(portableRoot);
        CreateDatabase(Path.Combine(portableRoot, "NetSpeedTest.db"), historyRecords: 7, profiles: 3);
        File.WriteAllText(Path.Combine(portableRoot, "theme.json"), "{\"Theme\":\"Light\"}");
        WriteMarker(programDir, "portable-copy", Path.Combine(temp.Path, "original-machine", "NetSpeedTest"));
        var markerBefore = FileState(Path.Combine(programDir, ".portable-data"));
        var portableBefore = Snapshot(portableRoot, "NetSpeedTest.db", new[] { "theme.json" });
        var probeCalls = 0;

        var result = StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot,
            programDir,
            probe: _ => { probeCalls++; return DirectoryProbeResult.Failed("已有标记不得探测默认或便携根"); },
            copyFile: (_, _) => throw new InvalidOperationException("已有标记不得复制")));

        Assert.Equal(0, probeCalls);
        Assert.Equal(StartupDataDirectoryKind.PortableExisting, result.Kind);
        Assert.Equal(portableRoot, result.RootDirectory);
        Assert.False(result.ShouldNotifyUser);
        Assert.Null(result.UserNotice);
        Assert.False(Directory.Exists(defaultRoot));
        AssertUnchanged(portableRoot, portableBefore);
        Assert.Equal(markerBefore, FileState(Path.Combine(programDir, ".portable-data")));
    }

    [Fact]
    public void Existing_marker_with_missing_portable_directory_fails_clearly_without_fallback_creation_or_overwrite()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-marker-missing-");
        var defaultRoot = Path.Combine(temp.Path, "healthy-system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        SeedSource(defaultRoot, historyRecords: 2, profiles: 1);
        WriteMarker(programDir, "portable-copy", defaultRoot);
        var markerBefore = FileState(Path.Combine(programDir, ".portable-data"));
        var sourceBefore = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames);
        var probeCalls = 0;

        var error = Assert.Throws<StartupDataDirectoryException>(() => StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot, programDir,
            probe: _ => { probeCalls++; return DirectoryProbeResult.Ok(); },
            copyFile: (_, _) => throw new InvalidOperationException("不得回退复制"))));

        Assert.Equal(0, probeCalls);
        Assert.Contains("便携数据目录缺失", error.Message);
        Assert.Contains("不会回退到系统数据目录", error.Message);
        Assert.False(Directory.Exists(Path.Combine(programDir, "data")));
        Assert.Equal(markerBefore, FileState(Path.Combine(programDir, ".portable-data")));
        AssertUnchanged(defaultRoot, sourceBefore);
    }

    [Fact]
    public void Existing_marker_with_corrupt_portable_database_fails_clearly_without_rebuilding_or_fallback()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-marker-corrupt-");
        var defaultRoot = Path.Combine(temp.Path, "healthy-system-data");
        var programDir = Path.Combine(temp.Path, "program");
        var portableRoot = Path.Combine(programDir, "data");
        Directory.CreateDirectory(portableRoot);
        SeedSource(defaultRoot, historyRecords: 2, profiles: 1);
        var portableDb = Path.Combine(portableRoot, "NetSpeedTest.db");
        var corruptBytes = Encoding.UTF8.GetBytes("this is a corrupted portable database, not sqlite format 3");
        File.WriteAllBytes(portableDb, corruptBytes);
        WriteMarker(programDir, "portable-copy", defaultRoot);
        var markerBefore = FileState(Path.Combine(programDir, ".portable-data"));
        var sourceBefore = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames);
        var probeCalls = 0;

        var error = Assert.Throws<StartupDataDirectoryException>(() => StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot, programDir,
            probe: _ => { probeCalls++; return DirectoryProbeResult.Ok(); },
            copyFile: (_, _) => throw new InvalidOperationException("不得回退复制"))));

        Assert.Equal(0, probeCalls);
        Assert.Contains("便携数据库损坏或不可用", error.Message);
        Assert.Contains("不会覆盖、重建便携数据", error.Message);
        Assert.Equal(corruptBytes, File.ReadAllBytes(portableDb)); // 损坏的便携文件也原样保留供人工恢复，不静默覆盖。
        Assert.Equal(markerBefore, FileState(Path.Combine(programDir, ".portable-data")));
        AssertUnchanged(defaultRoot, sourceBefore);
    }

    [Fact]
    public void Portable_root_not_writable_reports_failure_without_marker_or_switch_and_preserves_default()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-portable-blocked-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        SeedSource(defaultRoot, historyRecords: 5, profiles: 1);
        var sourceBefore = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames);
        var portableBlocked = Path.Combine(programDir, "data");
        File.WriteAllText(portableBlocked, "a file blocks the portable data directory");

        var error = Assert.Throws<StartupDataDirectoryException>(() => StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot, programDir, probe: FailDefaultUseRealPortable(defaultRoot))));

        Assert.Contains("便携数据目录也无法使用", error.Message);
        Assert.Contains("未创建便携标记", error.Message);
        Assert.Equal("a file blocks the portable data directory", File.ReadAllText(portableBlocked));
        Assert.False(File.Exists(Path.Combine(programDir, ".portable-data")));
        AssertUnchanged(defaultRoot, sourceBefore);
        Assert.Equal(new[] { portableBlocked }, Directory.GetFiles(programDir));
        Assert.Empty(Directory.GetDirectories(programDir));
    }

    [Fact]
    public void Portable_probe_failure_after_creating_directory_cleans_new_empty_root_and_writes_no_marker()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-portable-probe-fail-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        SeedSource(defaultRoot, historyRecords: 2, profiles: 1);
        var sourceBefore = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames);

        var error = Assert.Throws<StartupDataDirectoryException>(() => StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot, programDir,
            probe: directory =>
            {
                if (PathsEqual(directory, defaultRoot)) return DirectoryProbeResult.Failed(SimulatedDefaultFailure);
                Directory.CreateDirectory(directory); // 模拟便携根目录刚建好就发现无法完成读写探针。
                return DirectoryProbeResult.Failed("模拟便携根读写探针失败");
            })));

        Assert.Contains("无法安全启动", error.Message);
        Assert.False(Directory.Exists(Path.Combine(programDir, "data")));
        Assert.False(File.Exists(Path.Combine(programDir, ".portable-data")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(programDir));
        AssertUnchanged(defaultRoot, sourceBefore);
    }

    [Fact]
    public void Copy_failure_midway_cleans_unfinished_portable_data_without_marker_switch_or_source_change()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-copy-fail-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        SeedSource(defaultRoot, historyRecords: 11, profiles: 2);
        var sourceBefore = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames);
        var copiedFiles = new List<string>();

        var error = Assert.Throws<StartupDataDirectoryException>(() => StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot, programDir,
            probe: FailDefaultUseRealPortable(defaultRoot),
            copyFile: (source, destination) =>
            {
                if (Path.GetFileName(source) == "NetSpeedTest.db") throw new IOException("模拟复制数据库时磁盘中断");
                File.Copy(source, destination, overwrite: false);
                copiedFiles.Add(Path.GetFileName(destination));
            })));

        Assert.Contains("准备程序旁便携数据副本时失败", error.Message);
        Assert.Contains("模拟复制数据库时磁盘中断", error.Message);
        Assert.Contains("未写入便携标记", error.Message);
        Assert.NotEmpty(copiedFiles); // 配置已部分复制到暂存区，随后数据库复制失败。
        Assert.False(Directory.Exists(Path.Combine(programDir, "data"))); // 新建的便携根及其中暂存半成品已整体清理。
        Assert.False(File.Exists(Path.Combine(programDir, ".portable-data")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(programDir));
        AssertUnchanged(defaultRoot, sourceBefore);
    }

    [Fact]
    public void Corrupt_source_database_is_never_treated_as_healthy_fallback_and_creates_no_portable_data_or_marker()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-corrupt-source-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        Directory.CreateDirectory(defaultRoot);
        var corruptDb = Path.Combine(defaultRoot, "NetSpeedTest.db");
        File.WriteAllBytes(corruptDb, Encoding.UTF8.GetBytes("corrupted original database bytes - must not be copied as healthy"));
        foreach (var config in ConfigNames) File.WriteAllText(Path.Combine(defaultRoot, config), $"{{\"probe\":\"{config}\"}}");
        var sourceBefore = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames);

        var error = Assert.Throws<StartupDataDirectoryException>(() => StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot, programDir, probe: FailDefaultUseRealPortable(defaultRoot))));

        Assert.Contains("原有数据库未通过完整性", error.Message);
        Assert.Contains("不能回退到便携数据副本", error.Message);
        Assert.False(Directory.Exists(Path.Combine(programDir, "data")));
        Assert.False(File.Exists(Path.Combine(programDir, ".portable-data")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(programDir));
        AssertUnchanged(defaultRoot, sourceBefore);
    }

    [Fact]
    public void Existing_unmarked_portable_database_is_never_overwritten_or_mixed_with_system_data()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-existing-portable-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        var portableRoot = Path.Combine(programDir, "data");
        Directory.CreateDirectory(portableRoot);
        SeedSource(defaultRoot, historyRecords: 4, profiles: 1);
        var existingPortable = Path.Combine(portableRoot, "NetSpeedTest.db");
        var sentinel = Encoding.UTF8.GetBytes("existing user portable database that must survive untouched");
        File.WriteAllBytes(existingPortable, sentinel);
        var sentinelState = FileState(existingPortable);
        var sourceBefore = Snapshot(defaultRoot, "NetSpeedTest.db", ConfigNames);
        var probeCalls = 0;

        var error = Assert.Throws<StartupDataDirectoryException>(() => StartupDataDirectory.Prepare(CreateOptions(
            defaultRoot, programDir,
            probe: path =>
            {
                probeCalls++;
                return PathsEqual(path, defaultRoot) ? DirectoryProbeResult.Failed(SimulatedDefaultFailure) : SqliteStartupProbe.ProbeDirectory(path);
            })));

        Assert.Contains("已存在数据文件", error.Message);
        Assert.Contains("缺少标记", error.Message);
        Assert.Equal(1, probeCalls); // 仅默认根探针；检测到未标记的既有便携数据后直接拒绝，不写、不覆盖。
        Assert.Equal(sentinel, File.ReadAllBytes(existingPortable));
        Assert.Equal(sentinelState, FileState(existingPortable));
        Assert.Equal(new[] { existingPortable }, Directory.GetFiles(portableRoot));
        Assert.False(File.Exists(Path.Combine(programDir, ".portable-data")));
        AssertUnchanged(defaultRoot, sourceBefore);
    }

    [Fact]
    public void Fallback_without_old_database_creates_new_portable_database_and_copies_only_existing_optional_configs()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-new-portable-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        Directory.CreateDirectory(defaultRoot);
        File.WriteAllText(Path.Combine(defaultRoot, "theme.json"), "{\"Theme\":\"Light\"}");
        var sourceBefore = Snapshot(defaultRoot, "theme.json");

        var result = StartupDataDirectory.Prepare(CreateOptions(defaultRoot, programDir, probe: FailDefaultUseRealPortable(defaultRoot)));

        var portableRoot = Path.Combine(programDir, "data");
        Assert.Equal(StartupDataDirectoryKind.PortableFallbackNew, result.Kind);
        Assert.True(result.UsesPortableData);
        Assert.True(result.ShouldNotifyUser);
        Assert.Contains("已在程序旁创建新的便携数据目录", result.UserNotice);
        Assert.Contains(portableRoot, result.UserNotice);
        Assert.Equal(new[] { "NetSpeedTest.db", "theme.json" },
            Directory.GetFiles(portableRoot).Select(Path.GetFileName).OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray());
        foreach (var absent in new[] { "appsettings.json", "web.json", "language.json", "NetSpeedTest.db-wal", "NetSpeedTest.db-shm" })
            Assert.False(File.Exists(Path.Combine(portableRoot, absent)));
        Assert.Equal("{\"Theme\":\"Light\"}", File.ReadAllText(Path.Combine(portableRoot, "theme.json")));
        Assert.Equal(Sha256(Path.Combine(defaultRoot, "theme.json")), Sha256(Path.Combine(portableRoot, "theme.json")));

        // 全新便携库由生产 DataService/ProfileService 初始化：表齐全、0 历史、默认配置 1 条，可立即被应用使用。
        var snapshot = SqliteDatabaseInspector.InspectImmutable(Path.Combine(portableRoot, "NetSpeedTest.db"));
        Assert.Equal(new DatabaseSnapshot(0, 1), snapshot);
        using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(programDir, ".portable-data"))))
            Assert.Equal("portable-new", doc.RootElement.GetProperty("mode").GetString());

        // 全新便携库写入后，下一次启动凭标记固定使用它，不再探测或创建/覆盖。
        var second = StartupDataDirectory.Prepare(CreateOptions(defaultRoot, programDir,
            probe: _ => throw new InvalidOperationException("已有便携标记不得再探测")));
        Assert.Equal(StartupDataDirectoryKind.PortableExisting, second.Kind);
        Assert.Equal(portableRoot, second.RootDirectory);
        Assert.False(second.ShouldNotifyUser);
        Assert.Null(second.UserNotice);

        // 原默认目录没有旧库：没有被创建数据库，只保留原 theme.json，哈希/mtime 不变。
        Assert.Equal(new[] { "theme.json" }, Directory.GetFiles(defaultRoot).Select(Path.GetFileName).ToArray());
        AssertUnchanged(defaultRoot, sourceBefore);
    }

    [Fact]
    public void Wal_and_shm_source_is_copied_as_recovered_consistent_snapshot_with_matching_counts()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-wal-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        Directory.CreateDirectory(defaultRoot);
        var sourceDb = Path.Combine(defaultRoot, "NetSpeedTest.db");
        using var writer = OpenUncheckpointedWalDatabase(sourceDb, historyRecords: 6, profiles: 2);
        Assert.True(File.Exists(sourceDb + "-wal"), "测试前置：源库应有未 checkpoint 的 WAL");
        Assert.Equal(6L, ScalarLong(writer, "SELECT COUNT(*) FROM SpeedTestRecords;"));
        var mainBefore = FileState(sourceDb);

        var result = StartupDataDirectory.Prepare(CreateOptions(defaultRoot, programDir, probe: FailDefaultUseRealPortable(defaultRoot)));

        var portableRoot = Path.Combine(programDir, "data");
        var portableDb = Path.Combine(portableRoot, "NetSpeedTest.db");
        Assert.Equal(StartupDataDirectoryKind.PortableFallbackCopied, result.Kind);
        Assert.Equal(new DatabaseSnapshot(6, 2), SqliteDatabaseInspector.InspectImmutable(portableDb));
        Assert.False(File.Exists(portableDb + "-wal"));
        Assert.False(File.Exists(portableDb + "-shm"));
        Assert.Equal(new[] { "NetSpeedTest.db" }, Directory.GetFiles(portableRoot).Select(Path.GetFileName).ToArray());
        // 原 WAL 数据库仍由原连接正常读取且未被我们的复制/校验替换；原主库文件未被写入。
        Assert.Equal(6L, ScalarLong(writer, "SELECT COUNT(*) FROM SpeedTestRecords;"));
        Assert.Equal(mainBefore, FileState(sourceDb));
        Assert.True(File.Exists(sourceDb + "-wal"));
    }

    [Fact]
    public void AppPaths_default_can_be_unified_to_selected_runtime_root_and_restored_for_tests()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-apppaths-runtime-");
        var runtimeRoot = Path.Combine(temp.Path, "portable-data");
        try
        {
            AppPaths.ResetRuntimeRootForTests();
            Assert.False(AppPaths.HasRuntimeRoot);

            AppPaths.UseRuntimeRoot(runtimeRoot);

            Assert.True(AppPaths.HasRuntimeRoot);
            var paths = AppPaths.Default;
            Assert.Same(paths, AppPaths.Default);
            Assert.Equal(Path.GetFullPath(runtimeRoot), paths.RootDirectory);
            Assert.Equal(paths.RootDirectory, paths.LocalDataDirectory);
            Assert.Equal(runtimeRoot, paths.EnsureLocalDataDirectory());
            Assert.True(Directory.Exists(runtimeRoot));
            Assert.Equal(Path.Combine(runtimeRoot, "NetSpeedTest.db"), paths.DatabasePath);
            Assert.Equal(Path.Combine(runtimeRoot, "appsettings.json"), paths.UserSettingsPath);
            Assert.Equal(Path.Combine(runtimeRoot, "web.json"), paths.WebSettingsPath);
            Assert.Equal(Path.Combine(runtimeRoot, "theme.json"), paths.ThemePath);
            Assert.Equal(Path.Combine(runtimeRoot, "language.json"), paths.LanguagePath);
            Assert.Equal(Path.Combine(runtimeRoot, "wwwroot"), paths.WebOverrideDirectory);
            Assert.Equal(Path.Combine(runtimeRoot, "appsettings.json"), new SettingsStore(paths).SettingsPath);
            Assert.Equal(paths.WebSettingsPath, new WebSettingsStore(paths).SettingsPath);

            // existing constructor must remain independent (temporary roots in all other tests).
            var independent = new AppPaths(Path.Combine(temp.Path, "independent"));
            Assert.Equal(Path.GetFullPath(Path.Combine(temp.Path, "independent")), independent.RootDirectory);
            Assert.NotEqual(paths.RootDirectory, independent.RootDirectory);
        }
        finally
        {
            AppPaths.ResetRuntimeRootForTests();
        }
        Assert.False(AppPaths.HasRuntimeRoot);
        Assert.False(File.Exists(Path.Combine(runtimeRoot, "theme.json"))); // 切根/恢复本身不写任何用户文件。
    }

    [Fact]
    public void Activating_fallback_result_redirects_default_AppPaths_to_portable_root_and_existing_marker_is_quiet()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-start-activate-");
        var defaultRoot = Path.Combine(temp.Path, "system-data");
        var programDir = Path.Combine(temp.Path, "program");
        Directory.CreateDirectory(programDir);
        SeedSource(defaultRoot, historyRecords: 2, profiles: 1);
        try
        {
            AppPaths.ResetRuntimeRootForTests();
            var first = StartupDataDirectory.Prepare(CreateOptions(defaultRoot, programDir, probe: FailDefaultUseRealPortable(defaultRoot)));
            StartupDataDirectory.Activate(first);

            Assert.Equal(Path.Combine(programDir, "data"), AppPaths.Default.RootDirectory);
            Assert.Equal(Path.Combine(programDir, "data", "NetSpeedTest.db"), AppPaths.Default.DatabasePath);
            Assert.Equal(Path.Combine(programDir, "data", "theme.json"), AppPaths.Default.ThemePath);
            Assert.Equal(Path.Combine(programDir, "data", "language.json"), AppPaths.Default.LanguagePath);
            Assert.Equal(Path.Combine(programDir, "data", "appsettings.json"), AppPaths.Default.UserSettingsPath);
            Assert.Equal(Path.Combine(programDir, "data", "web.json"), AppPaths.Default.WebSettingsPath);

            // 下一次真实启动（新进程的首次 Prepare，而不仅是一个对象重复调用）只返回 PortableExisting 且无提示。
            var secondProcess = StartupDataDirectory.Prepare(CreateOptions(defaultRoot, programDir, probe: _ => throw new InvalidOperationException("不得再探测")));
            Assert.Equal(StartupDataDirectoryKind.PortableExisting, secondProcess.Kind);
            Assert.False(secondProcess.ShouldNotifyUser);
            Assert.Null(secondProcess.UserNotice);
            Assert.Equal(first.RootDirectory, secondProcess.RootDirectory);
        }
        finally
        {
            AppPaths.ResetRuntimeRootForTests();
        }
    }

    [Fact]
    public void App_prepares_startup_data_directory_before_default_paths_and_prompts_only_for_a_new_portable_marker()
    {
        var source = ReadmeAssertions.ReadSourceFile("App.xaml.cs");

        var debugIndex = source.IndexOf("Logger.Enabled = true;", StringComparison.Ordinal);
        var prepareIndex = source.IndexOf("StartupDataDirectory.PrepareAndActivate()", StringComparison.Ordinal);
        var firstDefaultUseIndex = source.IndexOf("var paths = AppPaths.Default;", StringComparison.Ordinal);
        Assert.True(debugIndex >= 0 && prepareIndex > debugIndex, "启动数据目录准备必须在 Logger 开关之后、配置/SQLite 服务之前");
        Assert.True(firstDefaultUseIndex > prepareIndex, "AppPaths.Default 首次业务使用必须晚于 PrepareAndActivate");
        Assert.Equal(1, CountOccurrences(source, "StartupDataDirectory.PrepareAndActivate()"));

        var beforePrepare = source[..prepareIndex];
        Assert.DoesNotContain("var paths = AppPaths.Default;", beforePrepare, StringComparison.Ordinal);
        Assert.DoesNotContain("new DataService", beforePrepare, StringComparison.Ordinal);
        Assert.DoesNotContain("new ProfileService", beforePrepare, StringComparison.Ordinal);
        Assert.DoesNotContain("new MainWindow", beforePrepare, StringComparison.Ordinal);

        // 只在新创建便携标记（ShouldNotifyUser=true）时展示用户提示，并有一次性防重入标志；已有标记/默认目录不会弹该提示。
        Assert.Contains("if (!_startupNoticeShown && _startupDataDirectory is { ShouldNotifyUser: true, UserNotice: not null })", source, StringComparison.Ordinal);
        Assert.Contains("_startupNoticeShown = true;", source, StringComparison.Ordinal);
        Assert.Contains("System.Windows.MessageBox.Show(_startupDataDirectory.UserNotice", source, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(source, "MessageBox.Show(_startupDataDirectory.UserNotice"));
        // 两处都失败/标记损坏等明确错误必须可见，并正常结束进程而非无提示静默退出。
        Assert.Contains("ex is StartupDataDirectoryException", source, StringComparison.Ordinal);
        Assert.Contains("System.Windows.MessageBox.Show(message, \"启动错误\"", source, StringComparison.Ordinal);
        Assert.Contains("Environment.Exit(1);", source, StringComparison.Ordinal);
    }

    private static StartupDataDirectoryOptions CreateOptions(
        string defaultRoot,
        string programDir,
        Func<string, DirectoryProbeResult>? probe = null,
        Action<string, string>? copyFile = null,
        DateTime? now = null)
        => new()
        {
            DefaultRootDirectory = defaultRoot,
            ProgramDirectory = programDir,
            ProbeDirectory = probe ?? SqliteStartupProbe.ProbeDirectory,
            CopyFile = copyFile ?? StartupDataDirectory.CopyFileShared,
            UtcNow = now is { } fixedNow ? () => fixedNow : () => DateTime.UtcNow,
        };

    private static Func<string, DirectoryProbeResult> FailDefaultUseRealPortable(string defaultRoot)
        => directory => PathsEqual(directory, defaultRoot)
            ? DirectoryProbeResult.Failed(SimulatedDefaultFailure)
            : SqliteStartupProbe.ProbeDirectory(directory);

    private static bool PathsEqual(string first, string second)
        => string.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = 0; (index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0; index += value.Length) count++;
        return count;
    }

    private static void SeedSource(string defaultRoot, int historyRecords, int profiles)
    {
        Directory.CreateDirectory(defaultRoot);
        CreateDatabase(Path.Combine(defaultRoot, "NetSpeedTest.db"), historyRecords, profiles);
        File.WriteAllText(Path.Combine(defaultRoot, "appsettings.json"), "{\"SpeedTest\":{\"DurationSeconds\":10,\"Marker\":\"合成设置\"}}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(defaultRoot, "web.json"), "{\"WebServer\":{\"Port\":9480},\"Marker\":\"合成Web设置\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(defaultRoot, "theme.json"), "{\"Theme\":\"Dark\"}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(defaultRoot, "language.json"), "{\"Language\":\"zh-CN\"}", new UTF8Encoding(false));
    }

    private static void CreateDatabase(string path, int historyRecords, int profiles)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
        }.ToString());
        connection.Open();
        ExecuteNonQuery(connection, "PRAGMA journal_mode=WAL;");
        CreateSchema(connection);
        using var transaction = connection.BeginTransaction();
        for (var index = 0; index < historyRecords; index++)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO SpeedTestRecords (Timestamp) VALUES (@timestamp);";
            insert.Parameters.AddWithValue("@timestamp", $"2026-12-26T00:{index % 60:D2}:00Z");
            insert.ExecuteNonQuery();
        }
        for (var index = 0; index < profiles; index++)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO SpeedTestProfiles (Id, Name) VALUES (@id, @name);";
            insert.Parameters.AddWithValue("@id", $"profile-{index}");
            insert.Parameters.AddWithValue("@name", $"合成配置 {index}");
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    private static SqliteConnection OpenUncheckpointedWalDatabase(string path, int historyRecords, int profiles)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
        }.ToString());
        connection.Open();
        ExecuteNonQuery(connection, "PRAGMA journal_mode=WAL;");
        ExecuteNonQuery(connection, "PRAGMA wal_autocheckpoint=0;");
        CreateSchema(connection);
        using (var transaction = connection.BeginTransaction())
        {
            for (var index = 0; index < historyRecords; index++)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO SpeedTestRecords (Timestamp) VALUES (@timestamp);";
                insert.Parameters.AddWithValue("@timestamp", $"2026-12-26T01:{index % 60:D2}:00Z");
                insert.ExecuteNonQuery();
            }
            for (var index = 0; index < profiles; index++)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = "INSERT INTO SpeedTestProfiles (Id, Name) VALUES (@id, @name);";
                insert.Parameters.AddWithValue("@id", $"wal-profile-{index}");
                insert.Parameters.AddWithValue("@name", $"WAL 配置 {index}");
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        return connection;
    }

    private static void CreateSchema(SqliteConnection connection)
    {
        ExecuteNonQuery(connection,
            "CREATE TABLE IF NOT EXISTS SpeedTestRecords (Id INTEGER PRIMARY KEY AUTOINCREMENT, Timestamp TEXT NOT NULL);" +
            "CREATE TABLE IF NOT EXISTS SpeedTestProfiles (Id TEXT PRIMARY KEY, Name TEXT NOT NULL);");
    }

    private static void ExecuteNonQuery(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static long ScalarLong(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void ExecuteSql(string databasePath, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false, DefaultTimeout = 5,
        }.ToString());
        connection.Open();
        ExecuteNonQuery(connection, sql);
    }

    private static void WriteMarker(string programDir, string mode, string sourceDirectory)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["mode"] = mode,
            ["source"] = sourceDirectory,
            ["createdAtUtc"] = "2026-12-26T06:00:00.0000000Z",
        });
        File.WriteAllText(Path.Combine(programDir, ".portable-data"), json, new UTF8Encoding(false));
    }

    private static Dictionary<string, FileFingerprint> Snapshot(string root, params string[] names)
    {
        var snapshot = new Dictionary<string, FileFingerprint>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var path = Path.Combine(root, name);
            if (File.Exists(path)) snapshot[name] = FileState(path);
        }
        return snapshot;
    }

    private static Dictionary<string, FileFingerprint> Snapshot(string root, string first, string[] rest)
        => Snapshot(root, new[] { first }.Concat(rest).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

    private static FileFingerprint FileState(string path)
    {
        var info = new FileInfo(path);
        return new FileFingerprint(info.Length, info.LastWriteTimeUtc, Sha256(path));
    }

    private static void AssertUnchanged(string root, Dictionary<string, FileFingerprint> before)
    {
        foreach (var (name, state) in before)
        {
            var path = Path.Combine(root, name);
            Assert.True(File.Exists(path), $"源文件消失：{path}");
            Assert.Equal(state, FileState(path));
        }
    }

    private static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private readonly record struct FileFingerprint(long Length, DateTime LastWriteTimeUtc, string Sha256);
}
