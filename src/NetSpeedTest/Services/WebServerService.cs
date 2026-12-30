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

    /// <summary>
    /// index.html 中用于注入会话令牌的占位符，避免把令牌硬编码进静态资源。
    /// </summary>

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 每次启动生成的随机会话令牌（实现见 <see cref="WebSecurity"/>）。
    /// 保留在这里是因为 HTML 注入与既有测试都从这里取，值必须与鉴权用的是同一个。
    /// </summary>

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
            if (_listeners.Count > 0) return;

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
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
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
        try
        {
            ApplySecurityHeaders(ctx);
            AbortOnCancellation(ctx, requestCt);

            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            var method = ctx.Request.HttpMethod;
            var isLoopback = WebSecurity.IsLoopbackRequest(ctx.Request.RemoteEndPoint);
            var isRemoteAllowed = IsRemoteAllowed(ctx.Request.RemoteEndPoint);

            // F-01：路由前统一鉴权（恢复 E2b 之前的语义）：网段不允许，或「非回环 + 写方法 + 令牌无效」
            // 一律 403——非 API 的写请求也不能落到 404，否则「写操作被拒」的语义会被改写。
            if (WebSecurity.ShouldRejectWrite(method, isLoopback, isRemoteAllowed,
                    ctx.Request.Headers[WebSecurity.TokenHeaderName]))
            {
                Logger.Log($"Web request rejected: remote={ctx.Request.RemoteEndPoint} method={method} " +
                           $"loopback={isLoopback} allowed={isRemoteAllowed}");
                await WriteJsonAsync(ctx, 403, WebSecurity.ErrorPayload(403), requestCt);
                return;
            }

            if (method == "GET" && (path == "/" || path == "/index.html" || path.StartsWith("/assets/")))
            {
                await ServeStaticAsync(ctx, path, requestCt);
                return;
            }

            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                // P1-2：路由与业务逻辑在 WebApiDispatcher；这里只把 HttpListener 上下文翻译成请求/响应。
                // 分派层用同一个 ShouldRejectWrite 再判一次，API 行为不变。
                var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var key in ctx.Request.QueryString.AllKeys)
                {
                    if (key == null) continue;
                    query[key] = ctx.Request.QueryString[key] ?? "";
                }

                var body = method == "GET" ? "" : await ReadBodyAsync(ctx.Request, requestCt);
                var request = new WebApiRequest(
                    method,
                    path,
                    query,
                    body,
                    isLoopback,
                    isRemoteAllowed,
                    ctx.Request.Headers[WebSecurity.TokenHeaderName]);

                var response = await _dispatcher.DispatchAsync(request, requestCt);
                if (response.Payload is WebStatusSnapshot { Preparing: true })
                    ctx.Response.Headers["X-NST-Preparing"] = "1";
                await WriteJsonAsync(ctx, response.Status, response.Payload, requestCt);

                // F-11：关闭服务器必须在响应写出之后执行，否则客户端拿到的是连接重置。
                if (response.Effect == WebApiEffect.DisableServer) DeferStop();
                return;
            }

            await WriteJsonAsync(ctx, 404, new { error = "Not Found" }, requestCt);
        }
        catch (JsonException ex)
        {
            // 格式错误的请求体属于客户端问题，固定回 400 而不是 500。
            Logger.Log($"Malformed request body rejected: {ex.Message}");
            await SafeWriteErrorAsync(ctx, 400, CancellationToken.None);
        }
        catch (InvalidDataException ex)
        {
            Logger.Log($"Invalid request body rejected: {ex.Message}");
            await SafeWriteErrorAsync(ctx, 400, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Logger.Log($"Web request failed: {ex.Message}");
            await SafeWriteErrorAsync(ctx, 500, CancellationToken.None);
        }
    }

    /// <summary>
    /// FN-06：对所有响应统一追加安全响应头。
    /// </summary>

    private static void ApplySecurityHeaders(HttpListenerContext ctx)
    {
        try
        {
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        }
        catch (Exception ex)
        {
            Logger.Log($"Security header apply failed: {ex.Message}");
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

    /// <summary>
    /// FN-09：错误响应自身也要容错，避免在已中止的连接上再次抛出。
    /// </summary>

    private static async Task SafeWriteErrorAsync(HttpListenerContext ctx, int statusCode, CancellationToken ct)
    {
        try
        {
            await WriteJsonAsync(ctx, statusCode, WebSecurity.ErrorPayload(statusCode), ct);
        }
        catch (Exception ex)
        {
            Logger.Log($"Failed to write error response {statusCode}: {ex.Message}");
            try { ctx.Response.Abort(); } catch { }
        }
    }

    /// <summary>
    /// F-10：设置应用逻辑（已迁到 WebApiDispatcher）。
    /// 返回请求中显式指定的 webServerEnabled 值（未指定为 null），
    /// 由调用方在响应之后决定启停时机（F-11）。
    /// </summary>

    private static async Task<string> ReadBodyAsync(HttpListenerRequest request, CancellationToken ct)
    {
        if (request.ContentLength64 > MaxRequestBodyChars)
            throw new InvalidDataException("Request body too large");

        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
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

    private static async Task WriteJsonAsync(HttpListenerContext ctx, int statusCode, object? payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions));
        ctx.Response.StatusCode = statusCode;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes, ct);
        ctx.Response.OutputStream.Close();
    }
}
