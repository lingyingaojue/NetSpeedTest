using System.Globalization;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Models;

namespace NetSpeedTest.Services;

/// <summary>
/// 测速配置（Profile）管理服务
/// </summary>
public class ProfileService
{
    private readonly string _connectionString;

    /// <summary>
    /// 配置在数据库层面发生变化后触发。ImportFromFile 会合并为一次通知。
    /// </summary>
    public event Action? ProfilesChanged;

    public ProfileService(string connectionString, IConfiguration? config = null)
    {
        _connectionString = connectionString;
        InitializeTable();
        SeedDefaultProfiles(config);
    }

    private void InitializeTable()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS SpeedTestProfiles (
                Id TEXT PRIMARY KEY,
                Name TEXT NOT NULL,
                DownloadUrls TEXT NOT NULL,
                UploadUrls TEXT NOT NULL,
                CreatedAt TEXT NOT NULL,
                UpdatedAt TEXT NOT NULL
            )";
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// 首次启动时插入默认配置
    /// </summary>
    private void SeedDefaultProfiles(IConfiguration? config)
    {
        var existing = GetAllProfiles();
        if (existing.Count > 0) return;

        var dlUrls = new List<string>();
        var ulUrls = new List<string>();
        try
        {
            var nodes = config?.GetSection("PresetNodes").GetChildren();
            if (nodes != null)
            {
                foreach (var node in nodes)
                {
                    var dl = node["DownloadUrl"];
                    if (!string.IsNullOrWhiteSpace(dl) && !dlUrls.Contains(dl)) dlUrls.Add(dl);
                    var ul = node["UploadUrl"];
                    if (!string.IsNullOrWhiteSpace(ul) && !ulUrls.Contains(ul)) ulUrls.Add(ul);
                }
            }
        }
        catch { }

        if (dlUrls.Count == 0)
        {
            dlUrls.Add("https://speedtest.tele2.net/100MB.zip");
            dlUrls.Add("https://ipv4.download.thinkbroadband.com/100MB.zip");
            dlUrls.Add("https://proof.ovh.net/files/100Mb.dat");
        }
        if (ulUrls.Count == 0)
        {
            ulUrls.Add("https://speedtest.tele2.net/upload.php");
            ulUrls.Add("https://httpbin.org/post");
        }

        var defaultProfile = new SpeedTestProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = "默认配置",
            DownloadUrls = dlUrls,
            UploadUrls = ulUrls,
            CreatedAt = DateTime.Now,
            UpdatedAt = DateTime.Now
        };
        SaveProfile(defaultProfile);
    }

    /// <summary>
    /// 获取所有配置
    /// </summary>
    public List<SpeedTestProfile> GetAllProfiles()
    {
        var result = new List<SpeedTestProfile>();
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT * FROM SpeedTestProfiles ORDER BY UpdatedAt DESC";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new SpeedTestProfile
            {
                Id = reader.GetString(0),
                Name = reader.GetString(1),
                DownloadUrls = SafeDeserialize(reader.GetString(2)),
                UploadUrls = SafeDeserialize(reader.GetString(3)),
                CreatedAt = SafeParseDate(reader.GetString(4)),
                UpdatedAt = SafeParseDate(reader.GetString(5))
            });
        }
        return result;
    }

    private static DateTime SafeParseDate(string s)
    {
        try { return DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind); }
        catch (Exception ex) { Logger.Log($"Date parse failed: {ex.Message}"); return DateTime.MinValue; }
    }

    private static List<string> SafeDeserialize(string json)
    {
        try { return JsonSerializer.Deserialize<List<string>>(json) ?? new(); }
        catch (Exception ex) { Logger.Log($"JSON deserialize failed: {ex.Message}"); return new(); }
    }

    /// <summary>
    /// 保存配置（新建或更新）
    /// </summary>
    public void SaveProfile(SpeedTestProfile profile)
    {
        using (var conn = new SqliteConnection(_connectionString))
        {
            conn.Open();
            SaveProfileCore(conn, null, profile);
        }
        ProfilesChanged?.Invoke();
    }

    private static void SaveProfileCore(SqliteConnection conn, SqliteTransaction? transaction, SpeedTestProfile profile)
    {
        var updatedAt = DateTime.Now;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        // 更新时由数据库保留 CreatedAt，避免先查后写发生竞争。
        cmd.CommandText = """
            INSERT INTO SpeedTestProfiles (Id, Name, DownloadUrls, UploadUrls, CreatedAt, UpdatedAt)
            VALUES (@id, @name, @downloadUrls, @uploadUrls, @createdAt, @updatedAt)
            ON CONFLICT(Id) DO UPDATE SET Name=excluded.Name, DownloadUrls=excluded.DownloadUrls,
                UploadUrls=excluded.UploadUrls, UpdatedAt=excluded.UpdatedAt
            """;
        cmd.Parameters.AddWithValue("@id", profile.Id);
        cmd.Parameters.AddWithValue("@name", profile.Name);
        cmd.Parameters.AddWithValue("@downloadUrls", JsonSerializer.Serialize(profile.DownloadUrls));
        cmd.Parameters.AddWithValue("@uploadUrls", JsonSerializer.Serialize(profile.UploadUrls));
        cmd.Parameters.AddWithValue("@createdAt", profile.CreatedAt.ToString("O"));
        cmd.Parameters.AddWithValue("@updatedAt", updatedAt.ToString("O"));
        cmd.ExecuteNonQuery();
        profile.UpdatedAt = updatedAt;
    }

    /// <summary>
    /// 删除配置
    /// </summary>
    public void DeleteProfile(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using (var conn = new SqliteConnection(_connectionString))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            // 检查与写入在同一条语句中完成，避免桌面与 Web 同时删除最后两项。
            cmd.CommandText = """
                DELETE FROM SpeedTestProfiles WHERE Id = @id
                    AND EXISTS (SELECT 1 FROM SpeedTestProfiles WHERE Id <> @id)
                """;
            cmd.Parameters.AddWithValue("@id", id);
            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("配置不存在或已是最后一个测速配置");
        }
        ProfilesChanged?.Invoke();
    }

    // ========== 导入导出 ==========

    /// <summary>
    /// 从 .bin/.json 文件导入配置（HBCS 格式）。urlFilter 非空时在入库前过滤（返回 true 的 URL 被剔除）。
    /// </summary>
    public List<SpeedTestProfile> ImportFromFile(string filePath, Func<string, bool>? urlFilter = null)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("文件路径不能为空", nameof(filePath));
        var json = File.ReadAllText(filePath);
        var config = JsonSerializer.Deserialize<HbcsConfigFile>(json);

        if (config?.Profiles == null || config.Profiles.Count == 0)
            throw new InvalidDataException("配置文件中没有找到有效的测速配置");
        if (config.Format != HbcsConfigFile.FormatName)
            throw new InvalidDataException("文件格式与 HBCS 测速配置不符");

        // 过滤可能涉及域名解析，在拿到 SQLite 写锁前完成整批解析与校验。
        List<string> ReadUrls(List<string>? urls) => (urls ?? [])
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .Select(url => url.Trim())
            .Where(url => urlFilter == null || !urlFilter(url))
            .ToList();

        var imported = new List<SpeedTestProfile>();
        foreach (var entry in config.Profiles)
        {
            if (entry == null) continue;
            imported.Add(new SpeedTestProfile
            {
                Name = string.IsNullOrWhiteSpace(entry.Name) ? "导入配置" : entry.Name,
                DownloadUrls = ReadUrls(entry.DownloadUrls),
                UploadUrls = ReadUrls(entry.UploadUrls)
            });
        }
        if (imported.Count == 0)
            throw new InvalidDataException("配置文件中没有找到有效的测速配置");

        using (var conn = new SqliteConnection(_connectionString))
        {
            conn.Open();
            using var transaction = conn.BeginTransaction();
            foreach (var profile in imported)
                SaveProfileCore(conn, transaction, profile);
            transaction.Commit();
        }

        ProfilesChanged?.Invoke();
        return imported;
    }

    /// <summary>
    /// 导出所有配置到 .json 文件（兼容 HBCS 格式）
    /// </summary>
    public void ExportToFile(List<SpeedTestProfile> profiles, string filePath)
    {
        if (profiles == null)
            throw new ArgumentNullException(nameof(profiles));
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("文件路径不能为空", nameof(filePath));
        var config = new HbcsConfigFile
        {
            Profiles = profiles.Select((p, i) => new HbcsProfileEntry
            {
                Id = i + 1,
                Name = p.Name,
                DownloadUrls = p.DownloadUrls,
                UploadUrls = p.UploadUrls
            }).ToList()
        };

        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filePath, json);
    }
}
