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
public class WebServerService : IWebServerControl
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
    internal const string TokenPlaceholder = "%%NST_TOKEN%%";

    /// <summary>
    /// index.html 中用于注入版本号的占位符，版本号唯一来源为程序集版本。
    /// </summary>
    internal const string VersionPlaceholder = "%%NST_VERSION%%";

    /// <summary>
    /// 请求级超时，防止慢连接长期占用 RequestGate。
    /// </summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 每次启动生成的随机会话令牌（实现见 <see cref="WebSecurity"/>）。
    /// 保留在这里是因为 HTML 注入与既有测试都从这里取，值必须与鉴权用的是同一个。
    /// </summary>
    internal static string SessionToken => WebSecurity.SessionToken;

    /// <summary>
    /// 请求级取消：超时后中止本次响应，避免不再需要的连接继续占用资源。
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
        SaveSettings();
        if (_enabled)
        {
            Stop();
            Start();
        }
        else
        {
            StateChanged?.Invoke();
        }
        SaveSettings();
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
    private IEnumerable<int> GetPortCandidates()
    {
        var seen = new HashSet<int>();
        if (PortMode == WebServerPortMode.Custom)
        {
            if (PortHelper.IsValidPort(CustomPort)) yield return CustomPort;
            yield break;
        }

        var preferred = PortHelper.IsValidPort(CurrentPort) ? CurrentPort : PortHelper.DefaultPort;
        foreach (var port in PortHelper.GetCandidates(preferred))
        {
            if (seen.Add(port)) yield return port;
        }
    }

    private bool TryStartAtPort(int port, out Exception? error)
    {
        error = null;
        try
        {
            _bindings = BuildAdapterBindings(port);
            _bindingsBuiltAtUtc = DateTime.UtcNow;

            var loopback = StartListener($"http://127.0.0.1:{port}/", $"http://localhost:{port}/");
            if (loopback == null)
            {
                error = new InvalidOperationException($"无法监听 127.0.0.1:{port}");
                return false;
            }

            _listeners.Add(loopback);

            if (_allowLanAccess)
                StartLanListeners(port);

            _enabled = true;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            foreach (var listener in _listeners.ToArray())
            {
                var current = listener;
                _ = Task.Run(() => ListenLoopAsync(current, ct));
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex;
            CleanupListeners();
            _enabled = false;
            _lanReady = false;
            return false;
        }
    }
public void Stop()
    {
        lock (_gate)
        {
            try { _cts?.Cancel(); } catch { }
            CleanupListeners();
            _enabled = false;
            _lanReady = false;
            LastError = "";
            Logger.Log("Web server stopped");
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

    private void CleanupListeners()
    {
        foreach (var l in _listeners)
        {
            try { l.Stop(); } catch { }
            try { l.Close(); } catch { }
        }
        _listeners.Clear();
        _cts = null;
    }

    private void StartLanListeners(int port)
    {
        if (_bindings.Count == 0)
        {
            _lanError = LocalizationService.Get("WebServer_NoBindings");
            return;
        }
        _usingWildcardListener = false;

        try
        {
            EnsureUrlAcl(port);
        }
        catch (Exception ex)
        {
            _lanError = ex.Message;
            Logger.Log($"URL ACL setup failed: {ex.Message}");
        }

        try
        {
            // BUG-FW-006：就绪状态必须反映真实探测结果，不再无条件置 true。
            _firewallReady = EnsureFirewallRule(port);
            if (!_firewallReady && string.IsNullOrWhiteSpace(_lanError))
                _lanError = LocalizationService.Get("WebServer_LanNeedAdmin");
        }
        catch (Exception ex)
        {
            _firewallReady = false;
            if (string.IsNullOrWhiteSpace(_lanError)) _lanError = ex.Message;
            Logger.Log($"Firewall rule setup failed: {ex.Message}");
        }

        // 优先通配符监听：网卡/网段变化后无需重设 ACL
        var wildcard = StartListener($"http://+:{port}/");
        if (wildcard != null)
        {
            _listeners.Add(wildcard);
            _usingWildcardListener = true;
            _lanReady = true;
            _aclReady = true;
            _lanError = "";
            return;
        }

        // 回退：逐网卡监听其本机 IP
        var lanCount = 0;
        foreach (var binding in _bindings)
        {
            var listener = StartListener($"http://{binding.IPAddress}:{port}/");
            if (listener == null) continue;
            _listeners.Add(listener);
            lanCount++;
        }
        _lanReady = lanCount > 0;
        _aclReady = _lanReady;
        if (!_lanReady && string.IsNullOrWhiteSpace(_lanError))
            _lanError = LocalizationService.Get("WebServer_LanNeedAdmin");
    }

    private HttpListener? StartListener(params string[] prefixes)
    {
        var listener = new HttpListener();
        try
        {
            foreach (var prefix in prefixes) listener.Prefixes.Add(prefix);
            listener.Start();
            return listener;
        }
        catch (Exception ex)
        {
            Logger.Log($"Listener start failed for {string.Join(", ", prefixes)}: {ex.Message}");
            try { listener.Close(); } catch { }
            return null;
        }
    }

    private void EnsureUrlAcl(int port)
    {
        var user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        _ = RunNetsh($"http add urlacl url=http://+:{port}/ user=\"{user}\"");
    }

    internal const string FirewallRuleName = "NetSpeedTest Web Server";

    private bool EnsureFirewallRule(int port) => EnsureFirewallRule(port, RunNetsh);

    /// <summary>
    /// 同名规则幂等地重建为放行本端口的入站规则，并在 add 后真实探测确认（BUG-FW-006 / 决策 D8①）。
    /// 进程经 app.manifest 强制管理员运行；netsh 无权限时 add 抛异常（调用方据此置 FirewallReady=false），
    /// 不再吞掉异常后无条件报就绪。netsh 调用抽象为委托，便于单测注入「无权限 / show 无匹配 / 端口漂移」等情形。
    /// </summary>
    internal static bool EnsureFirewallRule(int port, Func<string, string> runNetsh)
    {
        // 先 delete 清理同名旧规则（可能本就不存在，容忍失败），再 add，端口漂移也能被修正；规则长期驻留、停止服务不删。
        try { runNetsh($"advfirewall firewall delete rule name=\"{FirewallRuleName}\""); } catch { /* 规则可能本就不存在 */ }

        // 无管理员权限时这里会抛，绝不静默成功。
        runNetsh($"advfirewall firewall add rule name=\"{FirewallRuleName}\" dir=in action=allow protocol=TCP localport={port} profile=any");

        var showOutput = runNetsh($"advfirewall firewall show rule name=\"{FirewallRuleName}\"");
        return ParseFirewallRulePresent(showOutput, port);
    }

    /// <summary>
    /// 解析 `netsh advfirewall firewall show rule` 输出，判定本产品规则是否存在且放行指定端口。
    /// netsh 字段名/枚举在中文系统会本地化，故只依赖固定 ASCII 规则名与不本地化的端口数字，并兼容中英文「无匹配 / Block」提示。
    /// </summary>
    internal static bool ParseFirewallRulePresent(string? netshOutput, int port)
    {
        if (string.IsNullOrWhiteSpace(netshOutput)) return false;
        if (netshOutput.Contains("No rules match", StringComparison.OrdinalIgnoreCase) ||
            netshOutput.Contains("没有与指定标准匹配", StringComparison.Ordinal))
            return false;
        if (!netshOutput.Contains(FirewallRuleName, StringComparison.Ordinal)) return false;
        // 我们只创建 allow 规则；若输出显示 Block/阻止则不放行。
        if (netshOutput.Contains("Block", StringComparison.OrdinalIgnoreCase) ||
            netshOutput.Contains("阻止", StringComparison.Ordinal))
            return false;
        // 端口数字独立出现（LocalPort 字段本地化，但数字本身不本地化），避免 8080 误匹配 80800。
        return System.Text.RegularExpressions.Regex.IsMatch(netshOutput, $@"(?<![0-9]){port}(?![0-9])");
    }

    private static string RunNetsh(string arguments)
    {
        var psi = new ProcessStartInfo("netsh.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(psi);
        if (process == null) throw new InvalidOperationException("无法启动 netsh");
        process.WaitForExit(10000);
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? output.Trim() : error.Trim());
        return string.IsNullOrWhiteSpace(error) ? output : output + Environment.NewLine + error;
    }

    /// <summary>
    /// 读取 Web 服务器状态。持久化实现集中在 <see cref="WebSettingsStore"/>（唯一读写点）。
    /// </summary>
    private WebSettings LoadSettings() => _webSettingsStore.Load();

    private void SaveSettings(bool? enabled = null)
    {
        var target = enabled ?? _enabled;
        _webSettingsStore.Save(new WebSettings
        {
            Enabled = target,
            AllowLanAccess = _allowLanAccess,
            PortMode = PortMode,
            CustomPort = CustomPort,
            LastActualPort = CurrentPort
        });
    }
    private List<AdapterAccessBinding> BuildAdapterBindings(int port)
    {
        var result = new List<AdapterAccessBinding>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback
                    || nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(unicast.Address)) continue;
                    var mask = unicast.IPv4Mask;
                    if (mask == null) continue;

                    var ipBytes = unicast.Address.GetAddressBytes();
                    var maskBytes = mask.GetAddressBytes();
                    if (ipBytes.Length != 4 || maskBytes.Length != 4) continue;
                    // 跳过 APIPA 链路本地地址（169.254.x.x），不是有效局域网段
                    if (ipBytes[0] == 169 && ipBytes[1] == 254) continue;

                    var networkBytes = new byte[4];
                    var prefixLength = 0;
                    for (var i = 0; i < 4; i++)
                    {
                        networkBytes[i] = (byte)(ipBytes[i] & maskBytes[i]);
                        prefixLength += CountBits(maskBytes[i]);
                    }

                    var subnet = new IPAddress(networkBytes);
                    result.Add(new AdapterAccessBinding
                    {
                        AdapterName = nic.Name,
                        Description = nic.Description,
                        IPAddress = unicast.Address.ToString(),
                        SubnetMask = mask.ToString(),
                        PrefixLength = prefixLength,
                        Subnet = $"{subnet}/{prefixLength}",
                        Url = $"http://{unicast.Address}:{port}/"
                    });
                }
            }
        }
        catch (Exception ex) { Logger.Log($"Build adapter bindings failed: {ex.Message}"); }

        return result
            .OrderByDescending(b => b.Subnet.StartsWith("192.168.") || b.Subnet.StartsWith("10."))
            .ThenByDescending(b => b.Subnet.StartsWith("172."))
            .ThenBy(b => b.AdapterName)
            .ToList();
    }

    private static int CountBits(byte value)
    {
        var count = 0;
        for (var i = 0; i < 8; i++)
            if ((value & (1 << i)) != 0) count++;
        return count;
    }

    /// <summary>
    /// 取绑定列表快照。集合会被网络变化事件整体替换，读取方必须在锁内取快照再使用。
    /// </summary>
    private List<AdapterAccessBinding> BindingsSnapshot()
    {
        lock (_bindingsGate) { return _bindings.ToList(); }
    }


    private void RefreshBindings(bool force = false)
    {
        lock (_bindingsGate)
        {
            var oldSignature = string.Join("|", _bindings.Select(b => $"{b.IPAddress}/{b.Subnet}"));
            if (!force && (DateTime.UtcNow - _bindingsBuiltAtUtc).TotalSeconds < 5) return;
            _bindings = BuildAdapterBindings(CurrentPort);
            var newSignature = string.Join("|", _bindings.Select(b => $"{b.IPAddress}/{b.Subnet}"));
            _bindingsBuiltAtUtc = DateTime.UtcNow;
            if (!string.Equals(oldSignature, newSignature, StringComparison.Ordinal))
                BindingsChanged?.Invoke();


        }
    }

    private void OnNetworkChanged()
    {
        try
        {
            RefreshBindings(force: true);

            // 通配符监听不依赖具体 IP；回退逐 IP 模式需要重新建立监听器。
            if (_enabled && _allowLanAccess && !_usingWildcardListener)
            {
                try
                {
                    Stop();
                    Start();
                }
                catch (Exception ex)
                {
                    Logger.Log($"Web server rebind failed: {ex.Message}");
                }
            }
            else
            {
                StateChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            Logger.Log($"Web server network refresh failed: {ex.Message}");
        }
    }


    private bool IsRemoteAllowed(IPEndPoint? endpoint)
    {
        if (endpoint == null) return false;
        var remote = endpoint.Address;
        if (IPAddress.IsLoopback(remote)) return true;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        if (remote.AddressFamily != AddressFamily.InterNetwork) return false;
        if (!_allowLanAccess) return false;
        RefreshBindings();

        var remoteBytes = remote.GetAddressBytes();
        foreach (var binding in BindingsSnapshot())
        {
            if (!IPAddress.TryParse(binding.IPAddress, out var local)) continue;
            if (!IPAddress.TryParse(binding.SubnetMask, out var mask)) continue;
            var localBytes = local.GetAddressBytes();
            var maskBytes = mask.GetAddressBytes();
            if (localBytes.Length != 4 || maskBytes.Length != 4) continue;

            var same = true;
            for (var i = 0; i < 4; i++)
            {
                if ((remoteBytes[i] & maskBytes[i]) == (localBytes[i] & maskBytes[i])) continue;
                same = false;
                break;
            }
            if (same) return true;
        }
        return false;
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

            if (!IsRemoteAllowed(ctx.Request.RemoteEndPoint))
            {
                await WriteJsonAsync(ctx, 403, WebSecurity.ErrorPayload(403), requestCt);
                return;
            }

            var path = ctx.Request.Url?.AbsolutePath ?? "/";
            var method = ctx.Request.HttpMethod;

            if (method == "GET" && (path == "/" || path == "/index.html" || path.StartsWith("/assets/")))
            {
                await ServeStaticAsync(ctx, path, requestCt);
                return;
            }

            if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            {
                // P1-2：路由与业务逻辑在 WebApiDispatcher；这里只把 HttpListener 上下文翻译成请求/响应。
                // 鉴权（网段、令牌）由分派层再判一次，保持与旧实现相同的 403 语义。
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
                    WebSecurity.IsLoopbackRequest(ctx.Request.RemoteEndPoint),
                    IsRemoteAllowed(ctx.Request.RemoteEndPoint),
                    ctx.Request.Headers[WebSecurity.TokenHeaderName]);

                var response = await _dispatcher.DispatchAsync(request, requestCt);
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

    private async Task ServeStaticAsync(HttpListenerContext ctx, string path, CancellationToken ct)
    {
        // 「/」映射到首页；其余为相对路径，解析顺序：用户覆盖目录 → 内嵌资源（无 exe 同级 wwwroot）。
        var relative = path == "/" ? "index.html" : path.TrimStart('/');
        if (!StaticAssetResolver.TryResolve(AppPaths.Default.WebOverrideDirectory, relative, out var bytes, out _)
            || bytes == null)
        {
            await WriteJsonAsync(ctx, 404, new { error = "Not Found" }, ct);
            return;
        }

        var ext = Path.GetExtension(relative).ToLowerInvariant();

        // F-01/M10：把会话令牌注入 HTML（占位符替换 + 兜底 meta），静态资源本身不含任何秘密。
        if (ext == ".html")
            bytes = InjectSessionToken(bytes);

        var contentType = ext switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".json" => "application/json; charset=utf-8",
            ".png" => "image/png",
            ".svg" => "image/svg+xml",
            _ => "application/octet-stream"
        };
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = contentType;
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes, ct);
        ctx.Response.OutputStream.Close();
    }

    /// <summary>
    /// 将 HTML 中的令牌与版本占位符替换为本次运行的实际值，并保证页面一定拿得到令牌（M10）：
    /// <list type="number">
    /// <item>有 <c>%%NST_TOKEN%%</c> / <c>%%NST_VERSION%%</c> → 照旧全量替换；</item>
    /// <item>已有 <c>&lt;meta name="nst-token"&gt;</c> / <c>nst-version</c> → 覆盖其 <c>content</c>，不重复插入；</item>
    /// <item>完全没有 → 在 <c>&lt;head&gt;</c> 之后插入（找不到 head 退到 <c>&lt;html&gt;</c> 之后，再不行前置）。</item>
    /// </list>
    /// 返回结果里不会残留占位符字面量。
    /// </summary>
    internal static byte[] InjectSessionToken(byte[] html)
    {
        var text = Encoding.UTF8.GetString(html);

        text = text.Replace(TokenPlaceholder, SessionToken, StringComparison.Ordinal)
                   .Replace(VersionPlaceholder, Helpers.AppVersion.Short, StringComparison.Ordinal);

        // 用户自定义覆盖页通常没有占位符：兜底把令牌/版本灌进 meta，否则页面写操作会被 403。
        text = UpsertMeta(text, "nst-token", SessionToken);
        text = UpsertMeta(text, "nst-version", Helpers.AppVersion.Short);

        return Encoding.UTF8.GetBytes(text);
    }

    /// <summary>
    /// 保证页面里有指定 name 的 meta 且 content 为给定值：
    /// 已存在则覆盖 content（不重复插入），不存在则插到 head 内。
    /// </summary>
    private static string UpsertMeta(string html, string name, string value)
    {
        var tagPattern = $@"<meta\b[^>]*\bname\s*=\s*[""']{Regex.Escape(name)}[""'][^>]*>";
        var contentPattern = @"\bcontent\s*=\s*(""[^""]*""|'[^']*')";

        var match = Regex.Match(html, tagPattern, RegexOptions.IgnoreCase);
        if (match.Success)
        {
            var tag = match.Value;
            string newTag;
            if (Regex.IsMatch(tag, contentPattern, RegexOptions.IgnoreCase))
            {
                newTag = Regex.Replace(tag, contentPattern, _ => $"content=\"{value}\"", RegexOptions.IgnoreCase);
            }
            else
            {
                // 没有 content 属性：插到标签闭合前（保留自闭合写法）。
                var insertAt = tag.EndsWith("/>", StringComparison.Ordinal) ? tag.Length - 2 : tag.Length - 1;
                newTag = tag.Insert(insertAt, $" content=\"{value}\"");
            }

            return html[..match.Index] + newTag + html[(match.Index + match.Length)..];
        }

        var insertion = $"\n  <meta name=\"{name}\" content=\"{value}\" />";
        var head = Regex.Match(html, @"<head\b[^>]*>", RegexOptions.IgnoreCase);
        if (head.Success) return html.Insert(head.Index + head.Length, insertion);

        var root = Regex.Match(html, @"<html\b[^>]*>", RegexOptions.IgnoreCase);
        if (root.Success) return html.Insert(root.Index + root.Length, insertion);

        return insertion + html;
    }
}
