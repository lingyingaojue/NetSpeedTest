using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using NetSpeedTest.Models;
using NetSpeedTest.Services;

namespace NetSpeedTest.Storage;

/// <summary>
/// 内置 Web 服务器的持久化状态（<c>web.json</c>）。
/// 字段名与大小写保持 <c>Enabled/AllowLanAccess/PortMode/CustomPort/LastActualPort</c>，
/// 文件里其它未知字段原样保留；文件损坏时先备份，再退回默认状态。
/// </summary>
public sealed class WebSettings
{
    public bool Enabled { get; set; }

    public bool AllowLanAccess { get; set; } = true;

    public WebServerPortMode PortMode { get; set; } = WebServerPortMode.Auto;

    public int CustomPort { get; set; } = PortHelper.DefaultPort;

    public int LastActualPort { get; set; } = PortHelper.DefaultPort;
}

/// <summary><c>web.json</c> 的唯一读写实现。</summary>
public sealed class WebSettingsStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = false };

    private readonly AppPaths _paths;
    private readonly object _gate = new();

    public WebSettingsStore(AppPaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    /// <summary>web.json 绝对路径。</summary>
    public string SettingsPath => _paths.WebSettingsPath;

    /// <summary>读取设置；文件缺失或损坏时返回默认值，绝不抛异常。</summary>
    public WebSettings Load()
    {
        var result = new WebSettings();
        try
        {
            var path = _paths.WebSettingsPath;
            if (!File.Exists(path)) return result;

            var json = AtomicJsonFile.ReadAllTextWithRetry(path);
            if (string.IsNullOrWhiteSpace(json)) return result;

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException("root is not an object");

            result.Enabled = root.TryGetProperty("Enabled", out var enabled)
                             && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False
                             && enabled.GetBoolean();

            // 缺省（不含该键）视为允许局域网访问，保持与旧实现一致。
            result.AllowLanAccess = !root.TryGetProperty("AllowLanAccess", out var allow)
                                    || allow.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                                    || allow.GetBoolean();

            var modeText = root.TryGetProperty("PortMode", out var portMode) && portMode.ValueKind == JsonValueKind.String
                ? portMode.GetString()
                : null;
            result.PortMode = Enum.TryParse<WebServerPortMode>(modeText, ignoreCase: true, out var mode)
                ? mode
                : WebServerPortMode.Auto;

            var customPort = root.TryGetProperty("CustomPort", out var cp) && cp.TryGetInt32(out var c)
                ? c
                : PortHelper.DefaultPort;
            result.CustomPort = PortHelper.ClampPort(customPort);

            var lastPort = root.TryGetProperty("LastActualPort", out var lp) && lp.TryGetInt32(out var l)
                ? l
                : PortHelper.DefaultPort;
            result.LastActualPort = PortHelper.ClampPort(lastPort);
        }
        catch (JsonException ex)
        {
            Logger.Log($"Web settings is not valid JSON, backing up: {ex.Message}");
            AtomicJsonFile.BackupCorrupt(_paths.WebSettingsPath, out _);
        }
        catch (Exception ex)
        {
            Logger.Log($"Web state load failed: {ex.Message}");
        }

        return result;
    }

    /// <summary>写回设置；保留文件中的未知字段。返回 false 表示失败（已记日志）。</summary>
    public bool Save(WebSettings settings)
    {
        if (settings is null) return false;

        lock (_gate)
        {
            try
            {
                _paths.EnsureLocalDataDirectory();
                var path = _paths.WebSettingsPath;
                var root = LoadRoot(path);

                root["Enabled"] = settings.Enabled;
                root["AllowLanAccess"] = settings.AllowLanAccess;
                root["PortMode"] = settings.PortMode.ToString();
                root["CustomPort"] = settings.CustomPort;
                root["LastActualPort"] = settings.LastActualPort;

                AtomicJsonFile.WriteAllTextAtomic(path, root.ToJsonString(WriteOptions));
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log($"Web state save failed: {ex.Message}");
                return false;
            }
        }
    }

    private static JsonObject LoadRoot(string path)
    {
        if (!File.Exists(path)) return new JsonObject();

        try
        {
            var text = AtomicJsonFile.ReadAllTextWithRetry(path);
            if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
            if (JsonNode.Parse(text) is JsonObject obj) return obj;

            Logger.Log("Existing web settings root is not a JSON object, backing up.");
            AtomicJsonFile.BackupCorrupt(path, out _);
            return new JsonObject();
        }
        catch (JsonException ex)
        {
            Logger.Log($"Existing web settings is not valid JSON, backing up: {ex.Message}");
            AtomicJsonFile.BackupCorrupt(path, out _);
            return new JsonObject();
        }
    }
}
