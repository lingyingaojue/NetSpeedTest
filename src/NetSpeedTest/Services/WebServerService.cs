using System.Diagnostics;
using System.IO;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services.Contracts;
using NetSpeedTest.Services.Web;
using NetSpeedTest.Storage;

namespace NetSpeedTest.Services;

/// <summary>
/// 内置 Web 服务器：为 Web 界面提供 REST API 和静态文件服务。
/// 支持网卡网段映射：仅允许与本机任一网卡同网段的局域网设备访问。
/// 路由与业务逻辑在 <see cref="WebApiDispatcher"/>（不依赖 HttpListenerContext），
/// 本类只负责监听、鉴权入口、静态资源与服务器自身状态（P1-2）。
/// </summary>
public partial class WebServerService : IWebServerControl
{
    public int CurrentPort { get; private set; } = 8080;

    public WebServerPortMode PortMode { get; private set; } = WebServerPortMode.Auto;

    public int CustomPort { get; private set; } = 8080;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private const int MaxRequestBodyChars = 256 * 1024;

    private static readonly SemaphoreSlim RequestGate = new(64, 64);

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private static void AbortOnCancellation(HttpListenerContext ctx, CancellationToken ct)
    {
        if (!ct.CanBeCanceled) return;
        ct.Register(static state =>
        {
            var context = (HttpListenerContext)state!;
            try { context.Response.Abort(); } catch { }
        }, ctx);
    }

    private readonly IAppHost _host;

    private readonly ProfileService _profiles;

    private readonly DataService _data;

    private readonly SpeedTestOptions _options;

    private readonly WebApiDispatcher _dispatcher;

    private readonly NetworkMonitorService _networkMonitor;

    private readonly WebSettingsStore _webSettingsStore;

    private readonly SettingsStore _settingsStore;

    private bool _usingWildcardListener;

    private readonly object _gate = new();

    private readonly List<HttpListener> _listeners = new();

    private CancellationTokenSource? _cts;

    private bool _enabled;

    private bool _allowLanAccess = true;

    private bool _lanReady;

    private bool _aclReady;

    private bool _firewallReady;

    private string _lanError = "";

    private List<AdapterAccessBinding> _bindings = new();

    private readonly object _bindingsGate = new();

    private DateTime _bindingsBuiltAtUtc;

    public bool Enabled => _enabled;

    /// <summary>
    /// 是否允许与本机网卡同网段的局域网设备访问。
    /// </summary>

    public bool AllowLanAccess => _allowLanAccess;

    public bool LanReady => _lanReady;

    public bool AclReady => _aclReady;

    public bool FirewallReady => _firewallReady;

    public string LanError => _lanError;

    public IReadOnlyList<AdapterAccessBinding> Bindings => BindingsSnapshot();

    /// <summary>
    /// 最近一次启动失败信息；成功启动或停止后清空。
    /// </summary>

    public string LastError { get; private set; } = "";

    public event Action? StateChanged;

    /// <summary>
    /// 局域网绑定列表发生变化时触发。
    /// </summary>

    public event Action? BindingsChanged;

    public WebServerService(
        IAppHost host,
        ProfileService profiles,
        DataService data,
        SpeedTestOptions options,
        NetworkMonitorService networkMonitorService,
        WebSettingsStore webSettingsStore,
        SettingsStore settingsStore)
    {
        _host = host;
        _profiles = profiles;
        _data = data;
        _options = options;
        _networkMonitor = networkMonitorService;
        _webSettingsStore = webSettingsStore;
        _settingsStore = settingsStore;

        // 分派层只依赖接口，不接触 HttpListenerContext / UI；服务器自身作为 IWebServerControl 传进去。
        _dispatcher = new WebApiDispatcher(host, profiles, data, options, this, settingsStore);

        _networkMonitor.NetworkChanged += OnNetworkChanged;
        var settings = LoadSettings();
        _allowLanAccess = settings.AllowLanAccess;
        PortMode = settings.PortMode;
        CustomPort = settings.CustomPort;
        CurrentPort = settings.LastActualPort;
        _bindings = BuildAdapterBindings(CurrentPort);
        _bindingsBuiltAtUtc = DateTime.UtcNow;
    }

    // ==================== IWebServerControl ====================

    /// <summary>启动服务器并保存启用状态；UI 线程不可用/超时时返回 false。</summary>

    public bool Enable()
    {
        SetEnabled(true);
        SaveEnabled(true);
        return Enabled;
    }

    /// <summary>F-11：响应写出之后再停服务器，避免客户端拿到连接重置。</summary>

    public void DisableAfterResponse() => DeferStop();

    /// <summary>绑定信息超过阈值时重新采集。</summary>
    void IWebServerControl.RefreshBindingsIfStale() => RefreshBindings();

    /// <summary>对外暴露的绑定视图（<see cref="IWebServerControl"/> 契约）。</summary>
    IReadOnlyList<WebServerBindingView> IWebServerControl.Bindings => BindingsSnapshot()
        .Select(b => new WebServerBindingView
        {
            AdapterName = b.AdapterName,
            Description = b.Description,
            Ip = b.IPAddress,
            SubnetMask = b.SubnetMask,
            PrefixLength = b.PrefixLength,
            Subnet = b.Subnet,
            Url = b.Url
        })
        .ToArray();

    public void SetEnabled(bool enabled)
    {
        if (enabled) Start(); else Stop();
    }

    public void SetAllowLanAccess(bool allow)
    {
        if (_allowLanAccess == allow) return;
        _allowLanAccess = allow;

        try
        {
            if (_enabled)
            {
                Stop();
                Start();
            }
            else
            {
                StateChanged?.Invoke();
            }
        }
        finally
        {
            // 只在结尾落盘一次：Start/Stop 抛异常时也要把最终状态写下去，不能丢设置。
            SaveSettings();
        }
    }

    public void SetPortMode(WebServerPortMode mode, int customPort)
    {
        var oldMode = PortMode;
        var oldCustomPort = CustomPort;
        var oldCurrentPort = CurrentPort;
        var wasEnabled = _enabled;

        if (mode == WebServerPortMode.Custom && !PortHelper.IsValidPort(customPort))
            throw new ArgumentOutOfRangeException(nameof(customPort), "端口范围必须在 1024~65535");

        PortMode = mode;
        CustomPort = customPort;
        SaveSettings();

        if (!wasEnabled)
        {
            StateChanged?.Invoke();
            return;
        }

        Stop();
        Start();

        if (!_enabled)
        {
            var error = LastError;
            PortMode = oldMode;
            CustomPort = oldCustomPort;
            CurrentPort = oldCurrentPort;
            SaveSettings();
            Start();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "端口启动失败" : error);
        }
    }
    public void Start()
    {
        lock (_gate)
        {
            if (_enabled) return;

            try
            {
                _aclReady = false;
                _firewallReady = false;
                _lanReady = false;
                _lanError = "";

                Exception? lastError = null;
                var startedPort = -1;

                foreach (var port in GetPortCandidates())
                {
                    if (TryStartAtPort(port, out lastError))
                    {
                        startedPort = port;
                        break;
                    }
                }

                if (startedPort < 0)
                    throw new InvalidOperationException(lastError?.Message ?? "没有可用端口");

                CurrentPort = startedPort;
                SaveSettings();
                LastError = "";
                Logger.Log(_lanReady
                    ? $"Web server started on http://127.0.0.1:{CurrentPort} with LAN subnet mapping"
                    : $"Web server started loopback-only on http://127.0.0.1:{CurrentPort}");
            }
            catch (Exception ex)
            {
                Logger.Log($"Web server start failed: {ex.Message}");
                CleanupListeners();
                _enabled = false;
                _lanReady = false;
                LastError = ex.Message;
            }
        }
        StateChanged?.Invoke();
    }

    public void ApplySavedState()
    {
        var settings = LoadSettings();
        _allowLanAccess = settings.AllowLanAccess;
        PortMode = settings.PortMode;
        CustomPort = settings.CustomPort;
        CurrentPort = settings.LastActualPort;
        if (settings.Enabled) Start();
    }

    public void SaveEnabled(bool enabled)
    {
        // 保存实际生效状态：Start 失败时不会把 Enabled=true 持久化
        _ = enabled;
        SaveSettings(_enabled);
    }

    private async Task ListenLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch { break; }

            _ = Task.Run(async () =>
            {
                // F-12：请求级超时与服务器生命周期解耦，关闭服务不会直接掐断在途响应。
                using var requestCts = new CancellationTokenSource(RequestTimeout);
                var entered = false;
                try
                {
                    await RequestGate.WaitAsync(requestCts.Token);
                    entered = true;
                    await HandleContextAsync(ctx, requestCts.Token);
                }
                catch (OperationCanceledException) { ctx.Response.Abort(); }
                catch (Exception ex)
                {
                    ctx.Response.Abort();
                    Logger.Log($"Unhandled web request error: {ex}");
                }
                finally
                {
                    if (entered) RequestGate.Release();
                }
            });
        }
    }

    private async Task HandleContextAsync(HttpListenerContext ctx, CancellationToken requestCt)
    {
        AbortOnCancellation(ctx, requestCt);
        var request = ctx.Request;
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in request.QueryString.AllKeys)
        {
            if (key != null) query[key] = request.QueryString[key] ?? "";
        }
        var reply = await ProcessRequestAsync(request.HttpMethod, request.Url?.AbsolutePath ?? "/",
            request.RemoteEndPoint, request.Headers[WebSecurity.TokenHeaderName], query,
            request.InputStream, request.ContentLength64, requestCt);
        var response = ctx.Response;
        ApplyHeaders(reply, (key, value) => response.Headers[key] = value);
        response.StatusCode = reply.Status;
        response.ContentType = reply.ContentType;
        response.ContentLength64 = reply.Bytes.Length;
        await response.OutputStream.WriteAsync(reply.Bytes, requestCt);
        response.Close();
        if (reply.Effect == WebApiEffect.DisableServer) DeferStop();
    }

    private readonly record struct WebReply(int Status, string ContentType, byte[] Bytes,
        bool Preparing = false, WebApiEffect Effect = WebApiEffect.None);

    private static WebReply JsonReply(int status, object? payload, WebApiEffect effect = WebApiEffect.None) =>
        new(status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions),
            payload is WebStatusSnapshot { Preparing: true }, effect);

    private static void ApplyHeaders(WebReply reply, Action<string, string> set)
    {
        set("X-Content-Type-Options", "nosniff");
        set("X-Frame-Options", "DENY");
        set("Referrer-Policy", "no-referrer");
        if (reply.Preparing) set("X-NST-Preparing", "1");
    }

    // 两种监听方式共用同一入口，网段限制、写入校验、请求上限和响应格式保持一致。
    private async Task<WebReply> ProcessRequestAsync(string method, string path, IPEndPoint? remote,
        string? token, IReadOnlyDictionary<string, string> query, Stream input, long? length, CancellationToken ct)
    {
        try
        {
            var loopback = WebSecurity.IsLoopbackRequest(remote);
            var allowed = IsRemoteAllowed(remote);
            if (WebSecurity.ShouldRejectWrite(method, loopback, allowed, token))
            {
                Logger.Log($"Web request rejected: remote={remote} method={method} loopback={loopback} allowed={allowed}");
                return JsonReply(403, WebSecurity.ErrorPayload(403));
            }

            if (method == "GET" && (path == "/" || path == "/index.html" || path.StartsWith("/assets/", StringComparison.Ordinal)))
                return ServeStatic(path);

            if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                return JsonReply(404, new { error = "Not Found" });

            var body = method == "GET" ? "" : await ReadBodyAsync(input, length, ct);
            var request = new WebApiRequest(method, path, query, body, loopback, allowed, token);
            var response = await _dispatcher.DispatchAsync(request, ct);
            return JsonReply(response.Status, response.Payload, response.Effect);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            Logger.Log($"Invalid request body rejected: {ex.Message}");
            return JsonReply(400, WebSecurity.ErrorPayload(400));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Logger.Log($"Web request failed: {ex.Message}");
            return JsonReply(500, WebSecurity.ErrorPayload(500));
        }
    }

    /// <summary>
    /// F-11：先让响应完成写出，再在后台停止服务器。
    /// 立即 Stop() 会关闭 HttpListener，导致调用方收到连接重置而不是 200。
    /// </summary>

    private void DeferStop()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                // 200ms 是响应 flush 的宽限窗口，不是超时。
                await Task.Delay(200).ConfigureAwait(false);
                UiThread.Invoke(() => { SetEnabled(false); SaveEnabled(false); });
            }
            catch (Exception ex)
            {
                Logger.Log($"Deferred web server stop failed: {ex.Message}");
            }
        });
    }

    private static async Task<string> ReadBodyAsync(Stream input, long? length, CancellationToken ct)
    {
        if (length > MaxRequestBodyChars)
            throw new InvalidDataException("Request body too large");

        using var reader = new StreamReader(input, Encoding.UTF8, leaveOpen: true);
        var buffer = new char[4096];
        var sb = new StringBuilder();
        var total = 0;
        while (true)
        {
            // F-12：读取受请求级超时约束，慢速上传不能永久占住连接。
            var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (read == 0) break;
            total += read;
            if (total > MaxRequestBodyChars)
                throw new InvalidDataException("Request body too large");
            sb.Append(buffer, 0, read);
        }
        return sb.ToString();
    }
}
