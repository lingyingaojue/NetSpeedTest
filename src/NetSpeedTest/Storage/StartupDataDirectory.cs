using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Services;

namespace NetSpeedTest.Storage;

/// <summary>启动数据目录最终选定的模式。</summary>
public enum StartupDataDirectoryKind
{
    /// <summary>系统默认用户数据目录（%LOCALAPPDATA%\NetSpeedTest）通过真实读写探针，原样使用。</summary>
    SystemDefault,

    /// <summary>已有 .portable-data 标记：固定使用程序旁 data，不探测默认目录、不重拷。</summary>
    PortableExisting,

    /// <summary>默认目录不可写，已把健康原数据库与现有配置复制到程序旁 data 并校验成功。</summary>
    PortableFallbackCopied,

    /// <summary>默认目录不可写且没有旧数据库，已在程序旁创建全新的便携数据库。</summary>
    PortableFallbackNew
}

/// <summary>启动数据目录决策结果，供 App 统一接管 AppPaths.Default 与一次性提示。</summary>
public sealed class StartupDataDirectoryResult
{
    internal StartupDataDirectoryResult(
        StartupDataDirectoryKind kind,
        string rootDirectory,
        string defaultRootDirectory,
        string portableRootDirectory,
        string markerPath,
        string? userNotice)
    {
        Kind = kind;
        RootDirectory = rootDirectory;
        DefaultRootDirectory = defaultRootDirectory;
        PortableRootDirectory = portableRootDirectory;
        MarkerPath = markerPath;
        UserNotice = userNotice;
    }

    public StartupDataDirectoryKind Kind { get; }

    /// <summary>本进程最终选定的唯一数据根目录。</summary>
    public string RootDirectory { get; }

    /// <summary>系统默认根（%LOCALAPPDATA%\NetSpeedTest），原路径语义不变。</summary>
    public string DefaultRootDirectory { get; }

    /// <summary>程序旁便携根（&lt;exe 目录&gt;\data）。</summary>
    public string PortableRootDirectory { get; }

    /// <summary>便携标记（&lt;exe 目录&gt;\.portable-data）。</summary>
    public string MarkerPath { get; }

    public bool UsesPortableData => Kind != StartupDataDirectoryKind.SystemDefault;

    /// <summary>只有本次新创建便携标记（首次回退）才为 true；已有标记的后续启动为 false。</summary>
    public bool ShouldNotifyUser => Kind is StartupDataDirectoryKind.PortableFallbackCopied or StartupDataDirectoryKind.PortableFallbackNew;

    /// <summary>仅首次回退时的中文提示；其余情况为 null。</summary>
    public string? UserNotice { get; }
}

/// <summary>启动数据目录无法安全选定时的明确错误（消息为可直接展示的中文）。</summary>
public sealed class StartupDataDirectoryException : Exception
{
    public StartupDataDirectoryException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

/// <summary>目录读写探针结果。生产实现是 <see cref="SqliteStartupProbe.ProbeDirectory"/>。</summary>
internal sealed record DirectoryProbeResult(bool Success, string? ErrorMessage)
{
    public static DirectoryProbeResult Ok() => new(true, null);

    public static DirectoryProbeResult Failed(string errorMessage) => new(false, errorMessage);
}

/// <summary>测试可注入的启动选项；生产默认使用系统默认根、AppContext.BaseDirectory 与真实 SQLite 探针。</summary>
internal sealed class StartupDataDirectoryOptions
{
    public string DefaultRootDirectory { get; init; } = AppPaths.DefaultRootDirectory;

    public string ProgramDirectory { get; init; } = AppContext.BaseDirectory;

    public Func<string, DirectoryProbeResult> ProbeDirectory { get; init; } = SqliteStartupProbe.ProbeDirectory;

    public Action<string, string> CopyFile { get; init; } = StartupDataDirectory.CopyFileShared;

    public Func<DateTime> UtcNow { get; init; } = static () => DateTime.UtcNow;
}

/// <summary>
/// 启动数据目录容错：
/// 1. 默认根经真实 SQLite 读写探针可用 → 原样使用，不创建 data/标记；
/// 2. 有 .portable-data 标记 → 固定使用程序旁 data（只读校验，不探测默认、不重拷、不覆盖）；
/// 3. 默认探针失败 → 仅在原库健康时复制成一致快照，或原库不存在时创建全新便携库；全部校验成功才原子写标记。
/// 任何失败都不会写标记、不会切换根，且原目录只读不修改（默认目录仅允许探针临时库创建/删除）。
/// </summary>
internal static class StartupDataDirectory
{
    internal const string PortableDirectoryName = "data";
    internal const string MarkerFileName = ".portable-data";
    internal const string DatabaseFileName = "NetSpeedTest.db";

    internal const string MarkerModeCopied = "portable-copy";
    internal const string MarkerModeNew = "portable-new";

    private static readonly string[] ConfigFileNames =
    {
        "appsettings.json", "web.json", "theme.json", "language.json"
    };

    private static readonly string[] ReservedPortableNames =
    {
        "NetSpeedTest.db", "NetSpeedTest.db-wal", "NetSpeedTest.db-shm",
        "appsettings.json", "web.json", "theme.json", "language.json"
    };

    /// <summary>生产入口：使用真实系统/程序目录、真实 SQLite 探针；不读取环境变量。</summary>
    public static StartupDataDirectoryResult PrepareAndActivate(StartupDataDirectoryOptions? options = null)
    {
        var result = Prepare(options);
        Activate(result);
        return result;
    }

    /// <summary>把选定结果统一接管为进程级 AppPaths.Default。</summary>
    internal static void Activate(StartupDataDirectoryResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        AppPaths.UseRuntimeRoot(result.RootDirectory);
    }

    /// <summary>执行完整决策/复制/校验，但不修改全局 AppPaths（测试可隔离调用）。</summary>
    internal static StartupDataDirectoryResult Prepare(StartupDataDirectoryOptions? options = null)
    {
        options ??= new StartupDataDirectoryOptions();
        if (string.IsNullOrWhiteSpace(options.DefaultRootDirectory))
            throw new StartupDataDirectoryException("启动数据目录配置无效：系统数据目录为空。");
        if (string.IsNullOrWhiteSpace(options.ProgramDirectory))
            throw new StartupDataDirectoryException("启动数据目录配置无效：程序目录为空。");

        var defaultRoot = NormalizeDirectory(options.DefaultRootDirectory);
        var programDir = NormalizeDirectory(options.ProgramDirectory);
        var portableRoot = Path.Combine(programDir, PortableDirectoryName);
        var markerPath = Path.Combine(programDir, MarkerFileName);

        if (File.Exists(markerPath) || Directory.Exists(markerPath))
        {
            return PrepareFromExistingMarker(options, defaultRoot, portableRoot, markerPath);
        }

        return PrepareWithoutMarker(options, defaultRoot, programDir, portableRoot, markerPath);
    }

    private static StartupDataDirectoryResult PrepareFromExistingMarker(
        StartupDataDirectoryOptions options,
        string defaultRoot,
        string portableRoot,
        string markerPath)
    {
        // 已有标记：优先固定便携根。绝不探测默认目录、绝不回退、绝不重拷或新建覆盖。
        var marker = ReadMarker(markerPath);
        if (!Directory.Exists(portableRoot))
        {
            throw new StartupDataDirectoryException(
                $"检测到便携数据标记“{markerPath}”，但便携数据目录缺失：“{portableRoot}”。\n" +
                "为避免历史数据分叉，程序不会回退到系统数据目录，也不会静默新建或覆盖便携数据；原系统数据目录未被修改。\n" +
                "请从备份恢复程序旁的 data 目录后重试。");
        }

        var portableDb = Path.Combine(portableRoot, DatabaseFileName);
        if (!File.Exists(portableDb))
        {
            throw new StartupDataDirectoryException(
                $"检测到便携数据标记“{markerPath}”（mode={marker.Mode}），但便携数据库缺失：“{portableDb}”。\n" +
                "为避免历史数据分叉，程序不会回退到系统数据目录，也不会静默新建或覆盖便携数据；原系统数据目录未被修改。\n" +
                "请从备份恢复该数据库后重试。");
        }

        try
        {
            var snapshot = InspectPortableDatabase(portableDb);
            _ = snapshot; // 标记模式后续仍由同一便携根承载；这里只读验证可用，不比较历史/配置条数（运行期间会正常增减）。
        }
        catch (Exception ex)
        {
            throw new StartupDataDirectoryException(
                $"检测到便携数据标记“{markerPath}”，但便携数据库损坏或不可用：“{portableDb}”。\n" +
                $"校验失败：{ex.Message}\n" +
                "为避免损坏扩散或历史分叉，程序不会回退到系统数据目录，也不会覆盖、重建便携数据；原系统数据目录未被修改。\n" +
                "请修复或从备份恢复便携 data 目录后重试。", ex);
        }

        return new StartupDataDirectoryResult(
            StartupDataDirectoryKind.PortableExisting,
            portableRoot,
            defaultRoot,
            portableRoot,
            markerPath,
            userNotice: null);
    }

    private static StartupDataDirectoryResult PrepareWithoutMarker(
        StartupDataDirectoryOptions options,
        string defaultRoot,
        string programDir,
        string portableRoot,
        string markerPath)
    {
        // ① 无标记：先确保默认目录存在并做真实 SQLite 读写探针。成功则原样使用，不碰便携目录。
        DirectoryProbeResult defaultProbe;
        try
        {
            defaultProbe = options.ProbeDirectory(defaultRoot) ?? DirectoryProbeResult.Failed("探针未返回结果");
        }
        catch (Exception ex)
        {
            defaultProbe = DirectoryProbeResult.Failed(ex.Message);
        }

        if (defaultProbe.Success)
        {
            return new StartupDataDirectoryResult(
                StartupDataDirectoryKind.SystemDefault,
                defaultRoot,
                defaultRoot,
                portableRoot,
                markerPath,
                userNotice: null);
        }

        var defaultError = string.IsNullOrWhiteSpace(defaultProbe.ErrorMessage) ? "未知写入/读取错误" : defaultProbe.ErrorMessage!;

        // 默认探针失败后，防止覆盖已有便携数据：即使没有标记，data 下已有任何目标文件也拒绝继续。
        if (Directory.Exists(portableRoot))
        {
            foreach (var name in ReservedPortableNames)
            {
                var existing = Path.Combine(portableRoot, name);
                if (File.Exists(existing) || Directory.Exists(existing))
                {
                    throw new StartupDataDirectoryException(
                        $"系统数据目录当前无法写入（{defaultError}），且程序旁的便携数据目录已存在数据文件“{existing}”但缺少标记“{markerPath}”。\n" +
                        "为避免覆盖或混用已有便携数据，程序未复制、未覆盖、未写入标记；系统数据目录未被修改。\n" +
                        "请先备份并移走该便携数据文件，或恢复对应标记后重试。");
                }
            }
        }

        var sourceDb = Path.Combine(defaultRoot, DatabaseFileName);
        var sourceDbExists = File.Exists(sourceDb);
        var sourceHasSidecars = sourceDbExists
            && (File.Exists(sourceDb + "-wal") || File.Exists(sourceDb + "-shm"));

        // ② 默认数据库存在：先只读验证原库健康。损坏/非应用库明确报错，绝不当正常数据回退。
        // 无 WAL/SHM 时用 immutable 只读连接，保证不会在原目录生成任何锁/临时文件。
        DatabaseSnapshot? directSourceCounts = null;
        if (sourceDbExists && !sourceHasSidecars)
        {
            try
            {
                directSourceCounts = SqliteDatabaseInspector.InspectImmutable(sourceDb);
            }
            catch (Exception ex)
            {
                throw new StartupDataDirectoryException(
                    $"系统数据目录当前无法写入（{defaultError}），且原有数据库未通过完整性/应用表结构校验，不能回退到便携数据副本：\n{sourceDb}\n{ex.Message}\n" +
                    "原数据库未被修改；未复制数据、未创建便携库、未写入便携标记。请先备份并修复原数据库后重试。", ex);
            }
        }

        // ③ 在便携根做同样的真实探针；失败则明确报错，清理本次可能新建的空目录，不写标记。
        var portableRootExisted = Directory.Exists(portableRoot);
        DirectoryProbeResult portableProbe;
        try
        {
            portableProbe = options.ProbeDirectory(portableRoot) ?? DirectoryProbeResult.Failed("探针未返回结果");
        }
        catch (Exception ex)
        {
            portableProbe = DirectoryProbeResult.Failed(ex.Message);
        }

        if (!portableProbe.Success)
        {
            var portableError = string.IsNullOrWhiteSpace(portableProbe.ErrorMessage) ? "未知写入/读取错误" : portableProbe.ErrorMessage!;
            if (!portableRootExisted) TryDeleteEmptyDirectory(portableRoot, out _);
            throw new StartupDataDirectoryException(
                $"系统数据目录当前无法写入，程序旁的便携数据目录也无法使用，无法安全启动：\n" +
                $"系统数据目录：{defaultRoot}\n原因：{defaultError}\n" +
                $"便携数据目录：{portableRoot}\n原因：{portableError}\n" +
                "未复制数据、未切换数据目录、未创建便携标记；原系统数据目录未被修改。");
        }

        string? stagingDir = null;
        var createdFinalFiles = new List<string>();
        try
        {
            if (!Directory.Exists(programDir))
                throw new IOException($"程序目录不存在：{programDir}");

            stagingDir = Path.Combine(portableRoot, ".startup-staging-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stagingDir);

            // ④a 先复制存在的四类配置文件到暂存区，并逐个做 SHA-256 比对。
            var copiedConfigHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in ConfigFileNames)
            {
                var source = Path.Combine(defaultRoot, name);
                if (!File.Exists(source)) continue;

                var destination = Path.Combine(stagingDir, name);
                options.CopyFile(source, destination);
                var sourceHash = ComputeSha256(source);
                var destinationHash = ComputeSha256(destination);
                if (!string.Equals(sourceHash, destinationHash, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException($"配置文件复制后 SHA-256 不一致：{name}（源 {sourceHash}，副本 {destinationHash}）");
                }
                copiedConfigHashes[name] = sourceHash;
            }

            // ④b 数据库：健康原库做成一致快照；若没有旧库则创建全新便携库（应用表结构与默认配置）。
            var stagedDb = Path.Combine(stagingDir, DatabaseFileName);
            DatabaseSnapshot expectedCounts;
            if (sourceDbExists)
            {
                // 主库 + 存在的 -wal/-shm 一并复制到暂存副本，再让 SQLite 在副本上恢复并 checkpoint；原目录始终只读。
                options.CopyFile(sourceDb, stagedDb);
                if (sourceHasSidecars)
                {
                    foreach (var suffix in new[] { "-wal", "-shm" })
                    {
                        var sidecar = sourceDb + suffix;
                        if (File.Exists(sidecar)) options.CopyFile(sidecar, stagedDb + suffix);
                    }
                }

                SqliteDatabaseInspector.RecoverAndCheckpoint(stagedDb);
                // checkpoint 成功后主文件已包含全部已提交内容；副本的临时 WAL/SHM 不再需要。
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    var stagedSidecar = stagedDb + suffix;
                    if (File.Exists(stagedSidecar) && !TryDeleteFile(stagedSidecar))
                        throw new IOException($"暂存数据库的 {suffix} 清理失败：{stagedSidecar}");
                }

                var stagedCounts = SqliteDatabaseInspector.InspectImmutable(stagedDb);

                // 默认源计数：无 sidecar 时取前面 immutable 直读；有 WAL 时尝试以只读连接读取已提交快照，读不到则以恢复后的源快照计数为准。
                DatabaseSnapshot sourceCounts;
                if (directSourceCounts is not null)
                {
                    sourceCounts = directSourceCounts.Value;
                }
                else
                {
                    try
                    {
                        sourceCounts = SqliteDatabaseInspector.InspectReadOnly(sourceDb);
                    }
                    catch
                    {
                        sourceCounts = stagedCounts;
                    }
                }

                if (stagedCounts != sourceCounts)
                {
                    throw new IOException(
                        $"数据库复制快照计数与默认源不一致：副本(历史 {stagedCounts.HistoryRecords}/配置 {stagedCounts.Profiles})，" +
                        $"默认源(历史 {sourceCounts.HistoryRecords}/配置 {sourceCounts.Profiles})");
                }
                expectedCounts = sourceCounts;
            }
            else
            {
                CreateNewPortableDatabase(stagedDb);
                SqliteDatabaseInspector.RecoverAndCheckpoint(stagedDb);
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    var stagedSidecar = stagedDb + suffix;
                    if (File.Exists(stagedSidecar) && !TryDeleteFile(stagedSidecar))
                        throw new IOException($"新建便携数据库的 {suffix} 清理失败：{stagedSidecar}");
                }
                expectedCounts = SqliteDatabaseInspector.InspectImmutable(stagedDb);
            }

            // 暂存内容全部验证通过后才移动到最终便携根（此前不产生任何最终文件）。
            foreach (var stagedFile in Directory.GetFiles(stagingDir).OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(stagedFile);
                if (name is not (DatabaseFileName or "appsettings.json" or "web.json" or "theme.json" or "language.json"))
                {
                    throw new IOException($"暂存区出现未预期文件：{name}");
                }
                var finalPath = Path.Combine(portableRoot, name);
                if (File.Exists(finalPath) || Directory.Exists(finalPath))
                    throw new IOException($"拒绝覆盖已存在的便携文件：{finalPath}");
                File.Move(stagedFile, finalPath);
                createdFinalFiles.Add(finalPath);
            }
            Directory.Delete(stagingDir, recursive: false);
            stagingDir = null;

            // ④c 提升后再从最终位置验证：数据库完整性/应用表/计数，配置 SHA-256 与源一致。
            var finalDb = Path.Combine(portableRoot, DatabaseFileName);
            var finalCounts = SqliteDatabaseInspector.InspectImmutable(finalDb);
            if (finalCounts != expectedCounts)
            {
                throw new IOException(
                    $"便携副本最终计数校验失败：期望(历史 {expectedCounts.HistoryRecords}/配置 {expectedCounts.Profiles})，" +
                    $"实际(历史 {finalCounts.HistoryRecords}/配置 {finalCounts.Profiles})");
            }
            foreach (var (name, copiedHash) in copiedConfigHashes)
            {
                var finalConfig = Path.Combine(portableRoot, name);
                var finalHash = ComputeSha256(finalConfig);
                if (!string.Equals(copiedHash, finalHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"便携配置文件最终 SHA-256 与源不一致：{name}");
                var sourceConfig = Path.Combine(defaultRoot, name);
                if (!File.Exists(sourceConfig) || !string.Equals(ComputeSha256(sourceConfig), finalHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"便携配置文件与当前默认源内容不一致：{name}");
            }

            // ④d 所有数据已验证 → 最后才原子写标记。标记创建成功即代表本次新回退，之后只返回结果。
            var markerMode = sourceDbExists ? MarkerModeCopied : MarkerModeNew;
            WriteMarkerAtomically(markerPath, markerMode, defaultRoot, options.UtcNow(), expectedCounts);
            var kind = sourceDbExists ? StartupDataDirectoryKind.PortableFallbackCopied : StartupDataDirectoryKind.PortableFallbackNew;
            var notice = BuildFallbackNotice(kind, portableRoot);
            return new StartupDataDirectoryResult(kind, portableRoot, defaultRoot, portableRoot, markerPath, notice);
        }
        catch (Exception ex)
        {
            var cleanupIssues = new List<string>();
            try { SqliteConnection.ClearAllPools(); } catch { }

            // 清理本次新建的最终文件与暂存区；若 data 根是本次新建且已空则一并删除。绝不删除调用前已存在的内容。
            foreach (var created in createdFinalFiles)
            {
                if (!TryDeleteFile(created)) cleanupIssues.Add(created);
            }
            if (stagingDir is not null && Directory.Exists(stagingDir) && !TryDeleteDirectory(stagingDir))
                cleanupIssues.Add(stagingDir);
            if (!portableRootExisted && Directory.Exists(portableRoot) && !TryDeleteEmptyDirectory(portableRoot, out _))
                cleanupIssues.Add(portableRoot);

            var detail = ex.Message;
            var cleanupText = cleanupIssues.Count == 0
                ? "已清理本次产生的未完成便携文件"
                : "已尽力清理本次产生的未完成便携文件，但仍有残留（未写入标记，不会被当作便携数据使用）：" + string.Join("；", cleanupIssues);
            throw new StartupDataDirectoryException(
                $"系统数据目录当前无法写入（{defaultError}），准备程序旁便携数据副本时失败：{detail}\n" +
                $"{cleanupText}；未写入便携标记、未切换数据目录，原系统数据目录及其文件未被修改（只读复制/校验）。", ex);
        }
    }

    private static void CreateNewPortableDatabase(string stagedDb)
    {
        try
        {
            // 复用生产初始化：与正常首次启动完全相同的表结构，并播种默认配置。
            new DataService(stagedDb).Initialize();
            _ = new ProfileService($"Data Source={stagedDb}", config: null);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static string? BuildFallbackNotice(StartupDataDirectoryKind kind, string portableRoot)
    {
        if (kind == StartupDataDirectoryKind.PortableFallbackCopied)
        {
            return "系统数据目录当前无法写入，已改用程序旁的便携数据副本，原有历史/设置已复制保留，原数据未改动。\r\n\r\n" +
                   $"便携 data 路径：{portableRoot}";
        }
        if (kind == StartupDataDirectoryKind.PortableFallbackNew)
        {
            return "系统数据目录当前无法写入，已在程序旁创建新的便携数据目录（没有可复制的旧数据库）。\r\n\r\n" +
                   $"便携 data 路径：{portableRoot}";
        }
        return null;
    }

    private static PortableMarker ReadMarker(string markerPath)
    {
        string text;
        try
        {
            if (Directory.Exists(markerPath))
                throw new IOException("标记路径是一个目录而不是文件");
            text = File.ReadAllText(markerPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            throw new StartupDataDirectoryException(
                $"检测到便携数据标记“{markerPath}”，但标记无法读取：{ex.Message}。\n" +
                "为避免历史数据分叉，程序不会回退到系统数据目录，也不会覆盖或新建便携数据；原系统数据目录未被修改。请修复标记文件后重试。", ex);
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("标记根节点必须是 JSON 对象");
            var mode = root.TryGetProperty("mode", out var modeElement) && modeElement.ValueKind == JsonValueKind.String
                ? modeElement.GetString()
                : null;
            if (mode is not (MarkerModeCopied or MarkerModeNew))
                throw new InvalidDataException($"mode 缺失或不受支持：{mode ?? "<null>"}");
            var source = root.TryGetProperty("source", out var sourceElement) && sourceElement.ValueKind == JsonValueKind.String
                ? sourceElement.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(source)) throw new InvalidDataException("source 缺失或为空");
            var created = root.TryGetProperty("createdAtUtc", out var createdElement) && createdElement.ValueKind == JsonValueKind.String
                ? createdElement.GetString()
                : null;
            if (!DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                throw new InvalidDataException("createdAtUtc 缺失或不是有效时间");
            return new PortableMarker(mode, source!, created!);
        }
        catch (Exception ex)
        {
            throw new StartupDataDirectoryException(
                $"检测到便携数据标记“{markerPath}”，但标记内容损坏或格式不受支持：{ex.Message}。\n" +
                "为避免误用或覆盖便携数据，程序不会回退到系统数据目录，也不会重建/覆盖数据；原系统数据目录未被修改。请修复标记文件后重试。", ex);
        }
    }

    private static void WriteMarkerAtomically(
        string markerPath,
        string mode,
        string sourceDirectory,
        DateTime utcNow,
        DatabaseSnapshot counts)
    {
        var payload = new Dictionary<string, object?>
        {
            ["mode"] = mode,
            ["source"] = sourceDirectory,
            ["createdAtUtc"] = utcNow.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["historyRecords"] = counts.HistoryRecords,
            ["profileCount"] = counts.Profiles,
        };
        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        var tempMarker = Path.Combine(Path.GetDirectoryName(markerPath)!, $".portable-data.tmp-{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(tempMarker, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempMarker, markerPath, overwrite: false);
        }
        finally
        {
            if (File.Exists(tempMarker)) TryDeleteFile(tempMarker);
        }
    }

    private static DatabaseSnapshot InspectPortableDatabase(string portableDb)
    {
        // 有 WAL/SHM 时用普通只读连接读取已提交快照；没有时用 immutable 只读，绝不改动便携库。
        var hasSidecars = File.Exists(portableDb + "-wal") || File.Exists(portableDb + "-shm");
        return hasSidecars
            ? SqliteDatabaseInspector.InspectReadOnly(portableDb)
            : SqliteDatabaseInspector.InspectImmutable(portableDb);
    }

    private static string ComputeSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>
    /// 只读复制一个文件到尚不存在的目标：源以 FileShare.ReadWrite|Delete 打开，允许源是被 SQLite 正常打开/写入的数据库或 WAL。
    /// 目标使用 CreateNew，绝不覆盖已有文件。源文件仅被读取，不会被修改。
    /// </summary>
    internal static void CopyFileShared(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    private static string NormalizeDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        while (full.Length > root.Length && (full.EndsWith(Path.DirectorySeparatorChar) || full.EndsWith(Path.AltDirectorySeparatorChar)))
            full = full[..^1];
        return full;
    }

    private static bool TryDeleteFile(string path)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return true;
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 退避重试后再判断文件是否已消失。
            }
            if (!File.Exists(path)) return true;
            Thread.Sleep(35 * (attempt + 1));
        }
        return !File.Exists(path);
    }

    private static bool TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (!Directory.Exists(path)) return true;
                Directory.Delete(path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            if (!Directory.Exists(path)) return true;
            Thread.Sleep(35 * (attempt + 1));
        }
        return !Directory.Exists(path);
    }

    private static bool TryDeleteEmptyDirectory(string path, out string? error)
    {
        error = null;
        try
        {
            if (!Directory.Exists(path)) return true;
            if (Directory.EnumerateFileSystemEntries(path).Any())
            {
                error = "目录非空";
                return false;
            }
            Directory.Delete(path, recursive: false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    private sealed record PortableMarker(string Mode, string Source, string CreatedAtUtc);
}

internal readonly record struct DatabaseSnapshot(long HistoryRecords, long Profiles);

/// <summary>
/// 真实 SQLite 目录读写探针：在指定数据根创建唯一命名的临时探针库（不触碰正式库），启用 WAL、建表、插入、读回，
/// 随后删除探针及 -wal/-shm。探针失败或清理不净均视为该目录不可用。
/// </summary>
internal static class SqliteStartupProbe
{
    private const string ProbePrefix = ".nst-write-probe-";

    public static DirectoryProbeResult ProbeDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return DirectoryProbeResult.Failed("探针目录为空");

        string? probePath = null;
        try
        {
            Directory.CreateDirectory(directory);
            probePath = Path.Combine(directory, $"{ProbePrefix}{Guid.NewGuid():N}.db");
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = probePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
            }.ToString();

            var token = "nst-probe-" + Guid.NewGuid().ToString("N");
            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();

                using (var pragma = connection.CreateCommand())
                {
                    pragma.CommandText = "PRAGMA journal_mode=WAL;";
                    var mode = Convert.ToString(pragma.ExecuteScalar(), CultureInfo.InvariantCulture);
                    if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"SQLite 探针未能启用 WAL（返回 {mode ?? "<null>"}）");
                }

                using (var create = connection.CreateCommand())
                {
                    create.CommandText = "CREATE TABLE Probe (Id INTEGER PRIMARY KEY, Value TEXT NOT NULL);";
                    create.ExecuteNonQuery();
                }

                using (var insert = connection.CreateCommand())
                {
                    insert.CommandText = "INSERT INTO Probe (Id, Value) VALUES (1, @value);";
                    insert.Parameters.AddWithValue("@value", token);
                    if (insert.ExecuteNonQuery() != 1) throw new IOException("SQLite 探针插入未影响预期行数");
                }

                using (var read = connection.CreateCommand())
                {
                    read.CommandText = "SELECT Value FROM Probe WHERE Id = 1;";
                    var readBack = Convert.ToString(read.ExecuteScalar(), CultureInfo.InvariantCulture);
                    if (!string.Equals(readBack, token, StringComparison.Ordinal))
                        throw new IOException("SQLite 探针读回内容与写入不一致");
                }

                using (var check = connection.CreateCommand())
                {
                    check.CommandText = "PRAGMA quick_check;";
                    var checkResult = Convert.ToString(check.ExecuteScalar(), CultureInfo.InvariantCulture);
                    if (!string.Equals(checkResult, "ok", StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"SQLite 探针数据库 quick_check 未通过：{checkResult}");
                }
            }

            if (!CleanupProbeFiles(probePath))
                return DirectoryProbeResult.Failed("SQLite 探针文件清理失败（可能被杀毒/索引器占用）");
            return DirectoryProbeResult.Ok();
        }
        catch (Exception ex)
        {
            if (probePath is not null) _ = CleanupProbeFiles(probePath);
            return DirectoryProbeResult.Failed(ex.Message);
        }
    }

    private static bool CleanupProbeFiles(string probePath)
    {
        foreach (var path in new[] { probePath, probePath + "-wal", probePath + "-shm" })
        {
            var deleted = false;
            for (var attempt = 0; attempt < 8 && !deleted; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    deleted = !File.Exists(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
                if (!deleted) Thread.Sleep(25 * (attempt + 1));
            }
            if (!deleted) return false;
        }
        return true;
    }
}

/// <summary>只读检查应用 SQLite 库的完整性、关键表与计数（不修改被检查文件）。</summary>
internal static class SqliteDatabaseInspector
{
    public static DatabaseSnapshot InspectImmutable(string dbPath)
    {
        if (!File.Exists(dbPath)) throw new FileNotFoundException("数据库文件不存在", dbPath);
        var uri = new Uri(dbPath).AbsoluteUri + "?mode=ro&immutable=1";
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = uri,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        return Inspect(connection);
    }

    public static DatabaseSnapshot InspectReadOnly(string dbPath)
    {
        if (!File.Exists(dbPath)) throw new FileNotFoundException("数据库文件不存在", dbPath);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        return Inspect(connection);
    }

    /// <summary>对暂存副本执行正常 SQLite 打开/恢复并把 WAL 全部 checkpoint 进主文件。</summary>
    public static void RecoverAndCheckpoint(string stagedDbPath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = stagedDbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 5,
        }.ToString();
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var checkpoint = connection.CreateCommand();
        checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        using var reader = checkpoint.ExecuteReader();
        if (reader.Read() && reader.FieldCount >= 1 && !reader.IsDBNull(0) && reader.GetInt32(0) != 0)
            throw new IOException("数据库副本 WAL checkpoint 被占用（busy），无法形成一致快照");
    }

    private static DatabaseSnapshot Inspect(SqliteConnection connection)
    {
        AssertPragmaOk(connection, "PRAGMA integrity_check;");
        AssertPragmaOk(connection, "PRAGMA quick_check;");

        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var list = connection.CreateCommand())
        {
            list.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
            using var reader = list.ExecuteReader();
            while (reader.Read()) tables.Add(reader.GetString(0));
        }
        foreach (var required in new[] { "SpeedTestRecords", "SpeedTestProfiles" })
        {
            if (!tables.Contains(required))
                throw new InvalidDataException($"数据库不是完整的 NetSpeedTest 数据：缺少表 {required}");
        }

        return new DatabaseSnapshot(Count(connection, "SpeedTestRecords"), Count(connection, "SpeedTestProfiles"));
    }

    private static void AssertPragmaOk(SqliteConnection connection, string pragmaSql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = pragmaSql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            if (reader.FieldCount > 0 && !reader.IsDBNull(0)) rows.Add(reader.GetString(0));
        }
        if (rows.Count != 1 || !string.Equals(rows[0], "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{pragmaSql.TrimEnd(';')} 未通过：{(rows.Count == 0 ? "<无结果>" : string.Join(" | ", rows.Take(5)))}");
    }

    private static long Count(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }
}
