using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services.Contracts;
using NetSpeedTest.Services.Net;
using NetSpeedTest.Storage;

namespace NetSpeedTest.Services.Web;

/// <summary>一次 API 调用的输入（不依赖 HttpListenerContext，便于单测直接驱动）。</summary>
public sealed record WebApiRequest(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string>? QueryString,
    string Body,
    bool IsLoopback,
    bool IsRemoteAllowed,
    string? Token);

/// <summary>响应之后要执行的副作用（F-11：先回 200 再关服务器）。</summary>
public enum WebApiEffect
{
    None,

    /// <summary>响应写出后停止内置 Web 服务器。</summary>
    DisableServer
}

/// <summary>分派层的输出：状态码 + 负载 + 需要延后执行的副作用。</summary>
public sealed record WebApiResponse(int Status, object? Payload, WebApiEffect Effect = WebApiEffect.None);

/// <summary>
/// 网页 API 分派层（评审 M3 / P1-2）：只依赖 <see cref="IAppHost"/>、
/// <see cref="IWebServerControl"/> 与几个服务，不接触 HttpListenerContext，
/// 因此可以在没有 WPF Application 的单测里逐条驱动 9 个路由。
/// 状态码与错误文案必须与迁移前逐字一致。
/// </summary>
public sealed class WebApiDispatcher
{
    private readonly IAppHost _host;
    private readonly ProfileService _profiles;
    private readonly DataService _data;
    private readonly SpeedTestOptions _options;
    private readonly IWebServerControl _server;
    private readonly SettingsStore _settingsStore;
    private readonly object _optionsGate = new();

    public WebApiDispatcher(
        IAppHost host,
        ProfileService profiles,
        DataService data,
        SpeedTestOptions options,
        IWebServerControl server,
        SettingsStore settingsStore)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _server = server ?? throw new ArgumentNullException(nameof(server));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
    }

    /// <summary>
    /// FN-01：确认测速真正启动的最长等待时间。必须长于命令内部 15s 的 URL 预探测上限。
    /// 从 WebServerService 迁来，分派层不再依赖服务层常量。
    /// </summary>
    internal static readonly TimeSpan TestStartConfirmationTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// 确认窗口（默认沿用 <see cref="TestStartConfirmationTimeout"/>）。测试可缩短，避免等待 20 秒。
    /// </summary>
    internal TimeSpan ConfirmationTimeout { get; set; } = TestStartConfirmationTimeout;

    /// <summary>
    /// FN-01：等待宿主真正进入测速状态。命令内部存在前置准备阶段（适配器解析、URL 预探测对话框，最长 15s），
    /// 因此 200 必须等 <paramref name="isRunning"/> 翻转后才能返回，否则调用方拿到的是假成功。
    /// </summary>
    internal static async Task<bool> WaitForTestRunningAsync(Func<bool> isRunning, CancellationToken ct, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TestStartConfirmationTimeout);
        while (DateTime.UtcNow < deadline)
        {
            if (isRunning()) return true;
            try { await Task.Delay(100, ct); }
            catch (OperationCanceledException) { return false; }
        }
        return isRunning();
    }

    /// <summary>分派一次请求。鉴权失败 → 403；未知路由 → 404；请求体非法 → 400；其它 → 500。</summary>
    public async Task<WebApiResponse> DispatchAsync(WebApiRequest req, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(req);

        try
        {
            // F-01：与 HTTP 入口共用同一份鉴权判断（网段不允许 / 非回环写操作令牌无效 → 403）。
            if (WebSecurity.ShouldRejectWrite(req.Method, req.IsLoopback, req.IsRemoteAllowed, req.Token))
            {
                if (!req.IsRemoteAllowed)
                    return Error(403);

                Logger.Log($"Web request rejected: missing or invalid {WebSecurity.TokenHeaderName}");
                return Error(403);
            }

            var method = (req.Method ?? "").ToUpperInvariant();
            switch ((req.Path ?? "").ToLowerInvariant())
            {
                case "/api/status":
                    return Ok(_host.GetStatus(_server.CurrentPort) ?? (object)new WebStatusDegraded());

                case "/api/adapters":
                    return Ok(_host.GetAdapters());

                case "/api/adapters/select":
                    if (method == "POST") return HandleAdaptersSelect(req);
                    break;

                case "/api/profiles":
                    if (method == "GET") return Ok(_profiles.GetAllProfiles());
                    if (method == "POST") return await HandleProfilesPostAsync(req, ct);
                    break;

                case "/api/history":
                    if (method == "GET") return HandleHistoryGet(req);
                    if (method == "DELETE") return HandleHistoryDelete(req);
                    break;

                case "/api/settings":
                    if (method == "GET") return Ok(BuildSettingsView());
                    if (method == "POST") return HandleSettingsPost(req);
                    break;

                case "/api/test/start":
                    if (method == "POST") return await HandleTestStartAsync(req, ct);
                    break;

                case "/api/test/stop":
                    if (method == "POST") return await HandleTestStopAsync(req, ct);
                    break;

                case "/api/server":
                    if (method == "GET") return Ok(BuildServerInfo());
                    break;
            }

            return new WebApiResponse(404, new { error = "Not Found" });
        }
        catch (JsonException ex)
        {
            // 格式错误的请求体属于客户端问题，固定回 400 而不是 500。
            Logger.Log($"Malformed request body rejected: {ex.Message}");
            return Error(400);
        }
        catch (InvalidDataException ex)
        {
            Logger.Log($"Invalid request body rejected: {ex.Message}");
            return Error(400);
        }
        catch (Exception ex)
        {
            Logger.Log($"Web request failed: {ex.Message}");
            return Error(500);
        }
    }

    // ==================== 路由实现 ====================

    private WebApiResponse HandleAdaptersSelect(WebApiRequest req)
    {
        try
        {
            using var doc = JsonDocument.Parse(req.Body);
            var ids = ReadStringList(doc.RootElement, "adapterIds");

            var validIds = _host.GetAdapters().Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var selected = ids.Where(validIds.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (selected.Count == 0)
                return new WebApiResponse(400, new { error = "At least one valid adapter id is required" });

            if (!_host.ApplyAdapterSelection(selected))
                return new WebApiResponse(503, new { error = "UI unavailable", message = "Adapter selection could not be applied" });

            return Ok(new { ok = true, selectedAdapterIds = selected });
        }
        catch (Exception ex)
        {
            Logger.Log($"Adapter select failed: {ex}");
            return Error(400);
        }
    }

    private async Task<WebApiResponse> HandleProfilesPostAsync(WebApiRequest req, CancellationToken ct)
    {
        _ = ct;
        try
        {
            using var doc = JsonDocument.Parse(req.Body);
            var root = doc.RootElement;

            var profile = new SpeedTestProfile
            {
                Id = root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                    ? id.GetString()!
                    : Guid.NewGuid().ToString("N"),
                Name = root.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                DownloadUrls = ReadStringList(root, "downloadUrls"),
                UploadUrls = ReadStringList(root, "uploadUrls"),
                CreatedAt = DateTime.Now,
                UpdatedAt = DateTime.Now
            };

            if (root.TryGetProperty("delete", out var del) && del.ValueKind == JsonValueKind.True)
            {
                _profiles.DeleteProfile(profile.Id);
                return Ok(new { ok = true });
            }

            if (string.IsNullOrWhiteSpace(profile.Name))
                throw new InvalidDataException("Profile name is required");

            foreach (var u in profile.DownloadUrls.Concat(profile.UploadUrls))
            {
                if (!await TargetSafetyValidator.IsPublicHttpUrlAsync(u))
                    throw new InvalidDataException("Only public http/https URLs are allowed");
            }

            _profiles.SaveProfile(profile);
            return Ok(new { ok = true, id = profile.Id });
        }
        catch (Exception ex)
        {
            Logger.Log($"Profile save failed: {ex}");
            return Error(400);
        }
    }

    private WebApiResponse HandleHistoryGet(WebApiRequest req)
    {
        var page = int.TryParse(GetQuery(req, "page"), out var p) ? Math.Max(1, p) : 1;
        var pageSize = int.TryParse(GetQuery(req, "pageSize"), out var ps) ? Math.Clamp(ps, 1, 500) : 50;
        return Ok(new
        {
            total = _data.GetRecordCount(),
            page,
            pageSize,
            records = _data.GetRecords(page, pageSize)
        });
    }

    private WebApiResponse HandleHistoryDelete(WebApiRequest req)
    {
        var id = int.TryParse(GetQuery(req, "id"), out var v) ? v : -1;
        if (id > 0)
        {
            _data.DeleteRecord(id);
        }
        else if (string.Equals(GetQuery(req, "all"), "true", StringComparison.OrdinalIgnoreCase))
        {
            _data.ClearAllRecords();
        }
        else
        {
            return new WebApiResponse(400, new { error = "A valid id or all=true is required" });
        }

        return Ok(new { ok = true });
    }

    private WebSettingsView BuildSettingsView()
    {
        lock (_optionsGate) return ReadSettingsView();
    }

    private WebSettingsView ReadSettingsView() => new()
    {
        ThreadCount = _options.ThreadCount,
        TestTimeoutSec = _options.TestTimeoutSec,
        AverageDelaySec = _options.AverageDelaySec,
        RateWindowSec = _options.RateWindowSec,
        NicPollIntervalMs = _options.NicPollIntervalMs,
        ThreadRampUpMs = _options.ThreadRampUpMs,
        LatencyPollIntervalMs = _options.LatencyPollIntervalMs,
        JitterTargetHost = _options.JitterTargetHost,
        JitterPollIntervalMs = _options.JitterPollIntervalMs,
        PacketLossTargetHost = _options.PacketLossTargetHost,
        PacketLossPollIntervalMs = _options.PacketLossPollIntervalMs,
        CompensationEnabled = _options.CompensationEnabled,
        CompensationThreshold = _options.CompensationThreshold,
        CompensationConfirmSec = _options.CompensationConfirmSec,
        AdaptiveThreadsEnabled = _options.AdaptiveThreadsEnabled,
        IncludeVirtualAdapters = _options.IncludeVirtualAdapters,
        Theme = ThemeService.Current.ToString(),
        Language = LocalizationService.Current.ToString(),
        WebServerEnabled = _server.Enabled
    };

    private WebApiResponse HandleSettingsPost(WebApiRequest req)
    {
        // 只串行化 REST 请求，设置页和 UI 回调均不依赖此锁。
        lock (_optionsGate)
        {
            var candidate = new SpeedTestOptions();
            candidate.CopyFrom(_options);
            ThemeMode? theme;
            LanguageMode? language;
            bool? requestedWebServerEnabled;
            try
            {
                using var doc = JsonDocument.Parse(req.Body);
                (theme, language, requestedWebServerEnabled) = ReadSettings(doc.RootElement, candidate);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
            {
                Logger.Log($"Invalid settings: {ex.Message}");
                return Error(400);
            }

            SpeedSettingsPolicy.Clamp(candidate);
            var crossFieldError = SpeedSettingsPolicy.Validate(candidate);
            if (crossFieldError != null)
                return new WebApiResponse(400, new { error = crossFieldError, rejected = "testTimeoutSec<averageDelaySec" });

            string? uiError = null;
            bool Confirm()
            {
                uiError = ApplySettingsEffects(theme, language, requestedWebServerEnabled);
                return uiError == null;
            }

            if (!_settingsStore.SaveAndPublish(candidate, _options, Confirm))
                return uiError == null ? Error(500) : new WebApiResponse(503, new { error = "UI unavailable", message = uiError });

            // F-11：关闭 Web 服务器必须先回响应再停止，否则客户端拿到的是连接被重置。
            var stopAfterResponse = requestedWebServerEnabled == false && _server.Enabled;
            return new WebApiResponse(200, new { ok = true },
                stopAfterResponse ? WebApiEffect.DisableServer : WebApiEffect.None);
        }
    }

    private string? ApplySettingsEffects(ThemeMode? theme, LanguageMode? language, bool? enableServer)
    {
        var changeAppearance = theme.HasValue || language.HasValue;
        ThemeMode? oldTheme = theme.HasValue ? ThemeService.Current : null;
        LanguageMode? oldLanguage = language.HasValue ? LocalizationService.Current : null;
        // 服务器没有同步撤销启用的接口，必须最后启动；外观调用即使返回失败也可能只应用了其中一项，
        // 因此把“尝试过外观”作为回滚条件，避免留下半套主题/语言。
        var accepted = false;
        var serverStartAttempted = false;
        try
        {
            if (changeAppearance && !_host.ApplyAppearance(theme, language))
                return "Appearance could not be applied";

            serverStartAttempted = enableServer == true && !_server.Enabled;
            accepted = !serverStartAttempted || _server.Enable();
            return accepted ? null : "Web server could not be started";
        }
        catch (Exception ex)
        {
            Logger.Log($"Applying settings effects failed: {ex.Message}");
            return serverStartAttempted ? "Web server could not be started" : "Appearance could not be applied";
        }
        finally
        {
            if (!accepted && changeAppearance && !_host.ApplyAppearance(oldTheme, oldLanguage))
                Logger.Log("Could not restore appearance after settings update failed");
        }
    }

    /// <summary>只解析到无订阅者的副本；包括最后一个字段在内的整个请求通过验证前不触发任何副作用。</summary>
    private static (ThemeMode?, LanguageMode?, bool?) ReadSettings(JsonElement root, SpeedTestOptions options)
    {
        if (root.TryGetProperty("threadCount", out var threadCount)) options.ThreadCount = threadCount.GetInt32();
        if (root.TryGetProperty("testTimeoutSec", out var testTimeoutSec)) options.TestTimeoutSec = testTimeoutSec.GetInt32();
        if (root.TryGetProperty("averageDelaySec", out var averageDelaySec)) options.AverageDelaySec = averageDelaySec.GetInt32();
        if (root.TryGetProperty("rateWindowSec", out var rateWindowSec)) options.RateWindowSec = rateWindowSec.GetDouble();
        if (root.TryGetProperty("nicPollIntervalMs", out var nicPollIntervalMs)) options.NicPollIntervalMs = nicPollIntervalMs.GetInt32();
        if (root.TryGetProperty("threadRampUpMs", out var threadRampUpMs)) options.ThreadRampUpMs = threadRampUpMs.GetInt32();
        if (root.TryGetProperty("latencyPollIntervalMs", out var latencyPollIntervalMs)) options.LatencyPollIntervalMs = latencyPollIntervalMs.GetInt32();
        if (root.TryGetProperty("jitterTargetHost", out var jitterTargetHost)) options.JitterTargetHost = jitterTargetHost.GetString() ?? options.JitterTargetHost;
        if (root.TryGetProperty("jitterPollIntervalMs", out var jitterPollIntervalMs)) options.JitterPollIntervalMs = jitterPollIntervalMs.GetInt32();
        if (root.TryGetProperty("packetLossTargetHost", out var packetLossTargetHost)) options.PacketLossTargetHost = packetLossTargetHost.GetString() ?? options.PacketLossTargetHost;
        if (root.TryGetProperty("packetLossPollIntervalMs", out var packetLossPollIntervalMs)) options.PacketLossPollIntervalMs = packetLossPollIntervalMs.GetInt32();
        if (root.TryGetProperty("compensationEnabled", out var compensationEnabled)) options.CompensationEnabled = compensationEnabled.GetBoolean();
        if (root.TryGetProperty("compensationThreshold", out var compensationThreshold)) options.CompensationThreshold = compensationThreshold.GetDouble();
        if (root.TryGetProperty("compensationConfirmSec", out var compensationConfirmSec)) options.CompensationConfirmSec = compensationConfirmSec.GetInt32();
        if (root.TryGetProperty("adaptiveThreadsEnabled", out var adaptiveThreadsEnabled)) options.AdaptiveThreadsEnabled = adaptiveThreadsEnabled.GetBoolean();
        if (root.TryGetProperty("includeVirtualAdapters", out var includeVirtualAdapters)) options.IncludeVirtualAdapters = includeVirtualAdapters.GetBoolean();

        // P1-2：主题/语言属于界面能力，交给 IAppHost（实现方负责 UI 线程与持久化），
        // 分派层不再直接调用 ThemeService/LocalizationService，也不持有 UI 编组逻辑。
        ThemeMode? themeMode = null;
        LanguageMode? languageMode = null;
        if (root.TryGetProperty("theme", out var theme) && theme.ValueKind == JsonValueKind.String)
        {
            themeMode = theme.GetString() == nameof(ThemeMode.Light) ? ThemeMode.Light : ThemeMode.Dark;
        }

        if (root.TryGetProperty("language", out var language) && language.ValueKind == JsonValueKind.String)
        {
            languageMode = language.GetString() == nameof(LanguageMode.EnUS) ? LanguageMode.EnUS : LanguageMode.ZhCN;
        }

        bool? enableServer = root.TryGetProperty("webServerEnabled", out var webServerEnabled)
            ? webServerEnabled.GetBoolean() : null;
        return (themeMode, languageMode, enableServer);
    }

    private async Task<WebApiResponse> HandleTestStartAsync(WebApiRequest req, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(req.Body);
            var root = doc.RootElement;
            var mode = TestModeExtensions.FromWire(root.TryGetProperty("mode", out var m) ? m.GetString() : "download");
            var adapterIds = ReadStringList(root, "adapterIds");
            var urlList = ReadStringList(root, "urls");

            foreach (var u in urlList)
            {
                if (!await TargetSafetyValidator.IsPublicHttpUrlAsync(u))
                    throw new InvalidDataException("Only public http/https URLs are allowed");
            }

            var outcome = await _host.StartTestAsync(mode, adapterIds, urlList, ct);
            switch (outcome)
            {
                case WebTestStartOutcome.RunningConfirmed:
                    return Ok(new { ok = true });

                case WebTestStartOutcome.AlreadyRunning:
                    return new WebApiResponse(409, new { error = "already testing" });

                case WebTestStartOutcome.UiUnavailable:
                    Logger.Log("Test start aborted: UI thread did not complete the command within the timeout");
                    return new WebApiResponse(503, new { error = "UI unavailable", message = "The UI thread did not respond in time" });

                case WebTestStartOutcome.DidNotStart:
                    // FN-01：命令未真正执行时必须报 409，不能谎报 200 让调用方以为测速已启动。
                    return new WebApiResponse(409, new { error = "test did not start", message = "Command could not be executed" });
            }

            // FN-01：命令已执行但测速尚未真正进入运行态时必须等待状态翻转，否则 200 是假成功。
            if (!await WaitForTestRunningAsync(() => _host.IsTesting, ct, ConfirmationTimeout))
            {
                Logger.Log("Test start returned 409: command ran but the test never entered the running state");
                _host.ClearApiInitiatedTest();
                return new WebApiResponse(409, new { error = "test did not start", message = "The test did not enter the running state" });
            }

            return Ok(new { ok = true });
        }
        catch (Exception ex)
        {
            Logger.Log($"Test start failed: {ex}");
            return Error(400);
        }
    }

    private async Task<WebApiResponse> HandleTestStopAsync(WebApiRequest req, CancellationToken ct)
    {
        _ = req;
        var stopped = await _host.StopTestAsync(ct);
        if (!stopped)
        {
            Logger.Log("Test stop aborted: UI thread did not complete the command within the timeout");
            return new WebApiResponse(503, new { error = "UI unavailable", message = "The UI thread did not respond in time" });
        }

        return Ok(new { ok = true });
    }

    private WebServerInfoView BuildServerInfo()
    {
        _server.RefreshBindingsIfStale();
        return new WebServerInfoView
        {
            Enabled = _server.Enabled,
            PortMode = _server.PortMode.ToString(),
            CustomPort = _server.CustomPort,
            Port = _server.CurrentPort,
            Url = $"http://127.0.0.1:{_server.CurrentPort}",
            LanAccess = _server.AllowLanAccess,
            LanReady = _server.LanReady,
            AclReady = _server.AclReady,
            FirewallReady = _server.FirewallReady,
            // F-21：lanError 原始文本可能包含 netsh 输出、用户/域与 ACL 细节，对外脱敏。
            LanError = string.IsNullOrWhiteSpace(_server.LanError) ? "" : "LAN setup incomplete; see application log",
            Bindings = _server.Bindings.Select(b => new WebServerBindingView
            {
                AdapterName = b.AdapterName,
                Description = b.Description,
                Ip = b.Ip,
                SubnetMask = b.SubnetMask,
                PrefixLength = b.PrefixLength,
                Subnet = b.Subnet,
                Url = b.Url
            }).ToArray()
        };
    }

    // ==================== 辅助 ====================

    private static WebApiResponse Ok(object? payload) => new(200, payload);

    private static WebApiResponse Error(int statusCode) => new(statusCode, WebSecurity.ErrorPayload(statusCode));

    private static string? GetQuery(WebApiRequest req, string key)
        => req.QueryString != null && req.QueryString.TryGetValue(key, out var value) ? value : null;

    private static List<string> ReadStringList(JsonElement root, string property)
    {
        if (!root.TryGetProperty(property, out var arr) || arr.ValueKind != JsonValueKind.Array) return new();
        return arr.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString() ?? "")
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .ToList();
    }
}
