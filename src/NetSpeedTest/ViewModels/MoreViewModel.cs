using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using NetSpeedTest.Services;

namespace NetSpeedTest.ViewModels;

public partial class MoreViewModel : ObservableObject
{
    private readonly HttpClient _httpClient;
    private readonly NatDetectionService _natDetection;

    [ObservableProperty] private int _selectedTab;

    public List<string> Tabs { get; } = [
        "Ping 工具", "DNS 查询", "HTTP 测速",
        "路由追踪", "端口测试", "MTU 探测", "DNS 对比",
        "IP 归属", "公网 IP", "SSL 证书", "HTTP Header",
        "子网计算", "带宽换算", "时间戳", "文本哈希", "Base64", "UUID 生成", "NAT 检测"
    ];

    public MoreViewModel(HttpClient httpClient)
    {
        _httpClient = httpClient;
        _natDetection = new NatDetectionService(httpClient);
    }

    // ========== 0: Ping ==========
    [ObservableProperty] private string _pingHost = "8.8.8.8";
    [ObservableProperty] private int _pingCount = 4;
    [ObservableProperty] private string _pingResult = "";
    [ObservableProperty] private bool _isPinging;

    // PingReply 只报告整数毫秒；成功回包的 0 表示不到 1 ms，而不是缺测。
    private static string FormatPingTime(double ms, bool average = false) => ms < 1
        ? "<1 ms" : ms.ToString(average ? "F1" : "F0", CultureInfo.InvariantCulture) + " ms";

    internal static string FormatPingSummary(int sent, IReadOnlyList<long> times)
    {
        if (sent == 0) return "已发送=0 已接收=0 丢包率=--（无有效发送）";
        var lost = sent - times.Count;
        var summary = string.Create(CultureInfo.InvariantCulture,
            $"已发送={sent} 已接收={times.Count} 丢失={lost} ({lost * 100d / sent:0.#}% 丢包)");
        if (times.Count == 0) return summary;
        return summary + Environment.NewLine +
            $"最短={FormatPingTime(times.Min())} 最长={FormatPingTime(times.Max())} 平均={FormatPingTime(times.Average(), average: true)}";
    }

    internal Func<string, Task<(IPStatus Status, IPAddress? Address, long RoundtripTime, int? Ttl)>> PingProbe { get; init; }
        = async host =>
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 3000);
            return (reply.Status, reply.Address, reply.RoundtripTime, reply.Options?.Ttl);
        };

    [RelayCommand]
    private async Task StartPing(string? quantity)
    {
        if (IsPinging) return; IsPinging = true; PingResult = "";
        try
        {
            var host = PingHost.Trim();
            if (host.Length == 0)
            {
                PingResult = "发送失败: 请输入目标主机" + Environment.NewLine + FormatPingSummary(0, []);
                return;
            }
            // WPF 无法把输入转换成整数时会保留上一次的源值，命令应校验当前文本。
            var count = PingCount;
            if (quantity != null && !int.TryParse(quantity, out count))
            {
                PingResult = "请输入有效的整数次数";
                return;
            }
            count = Math.Clamp(count, 1, 100);
            var sb = new StringBuilder();
            sb.AppendLine($"Ping {host} ({count} 次)");
            sb.AppendLine(new string('-', 40));
            var times = new List<long>(count);
            int sent = 0;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var reply = await PingProbe(host);
                    sent++; // 发送异常不进入分母；已发送但超时则计丢失。
                    if (reply.Status == IPStatus.Success)
                    {
                        times.Add(reply.RoundtripTime);
                        var ttl = reply.Ttl.HasValue ? $" TTL={reply.Ttl}" : "";
                        sb.AppendLine($"来自 {reply.Address}: 时间={FormatPingTime(reply.RoundtripTime)}{ttl}");
                    }
                    else { sb.AppendLine($"来自 {reply.Address}: {reply.Status}"); }
                }
                catch (Exception ex) { sb.AppendLine($"发送失败: {ex.Message}"); }
                PingResult = sb.ToString();
                if (i < count - 1) await Task.Delay(500);
            }
            sb.AppendLine(new string('-', 40));
            sb.AppendLine(FormatPingSummary(sent, times));
            PingResult = sb.ToString();
        }
        catch (Exception ex) { PingResult = $"Ping 失败: {ex.Message}\n\n提示：部分系统需要管理员权限才能发送 ICMP 包"; }
        finally { IsPinging = false; }
    }

    // ========== 1: DNS 查询 ==========
    [ObservableProperty] private string _dnsHost = "github.com";
    [ObservableProperty] private string _dnsResult = "";
    [ObservableProperty] private bool _isResolving;

    internal Func<string, CancellationToken, Task<IPAddress[]>> DnsLookup { get; init; }
        = Dns.GetHostAddressesAsync;

    [RelayCommand]
    private async Task StartDns()
    {
        if (IsResolving) return;
        var host = DnsHost.Trim();
        // 系统解析空字符串会返回本机地址，不能把它展示成用户请求的域名结果。
        if (host.Length == 0) { DnsResult = "请输入域名或 IP 地址"; return; }
        IsResolving = true;
        DnsResult = "";
        var sb = new StringBuilder().AppendLine($"DNS 查询: {host}").AppendLine(new string('-', 40));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var addresses = await DnsLookup(host, timeout.Token);
            sb.AppendLine($"耗时: {sw.ElapsedMilliseconds}ms");
            if (addresses.Length == 0) sb.AppendLine("未返回可用地址");
            else sb.AppendLine($"结果 ({addresses.Length} 条):");
            foreach (var address in addresses) sb.AppendLine($"  {address} ({address.AddressFamily})");
        }
        catch (OperationCanceledException) { sb.AppendLine("域名解析超时"); }
        catch (Exception ex) { sb.AppendLine($"解析失败: {ex.Message}"); }
        finally
        {
            DnsResult = sb.ToString();
            IsResolving = false;
        }
    }

    // ========== 2: HTTP 测速 ==========
    [ObservableProperty] private string _httpUrl = "https://www.google.com";
    [ObservableProperty] private string _httpResult = "";
    [ObservableProperty] private bool _isHttpTesting;

    private static bool IsHttpUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0 && uri.Port > 0;

    [RelayCommand]
    private async Task StartHttp()
    {
        if (IsHttpTesting) return; IsHttpTesting = true; HttpResult = "";
        try
        {
            var url = HttpUrl.Trim();
            if (!IsHttpUrl(url)) { HttpResult = "请输入有效的 HTTP 或 HTTPS 地址"; return; }
            var sb = new StringBuilder(); sb.AppendLine($"HTTP 测速: {url}"); sb.AppendLine(new string('-', 40));
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var req = new HttpRequestMessage(HttpMethod.Head, url); var sw = System.Diagnostics.Stopwatch.StartNew();
                using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token); sw.Stop();
                sb.AppendLine($"状态码: {(int)resp.StatusCode} {resp.ReasonPhrase}"); sb.AppendLine($"响应时间: {sw.ElapsedMilliseconds}ms"); sb.AppendLine($"服务器: {resp.Headers.Server}"); sb.AppendLine($"Content-Type: {resp.Content.Headers.ContentType}");
                if (resp.Content.Headers.ContentLength.HasValue) sb.AppendLine($"Content-Length: {resp.Content.Headers.ContentLength} bytes");
            }
            catch (OperationCanceledException) { sb.AppendLine("请求超时"); }
            catch (Exception ex) { sb.AppendLine($"请求失败: {ex.Message}"); }
            HttpResult = sb.ToString();
        }
        catch (Exception ex) { HttpResult = $"测速失败: {ex.Message}"; }
        finally { IsHttpTesting = false; }
    }

    // ========== 3: 路由追踪 ==========
    [ObservableProperty] private string _traceHost = "8.8.8.8";
    [ObservableProperty] private string _traceResult = "";
    [ObservableProperty] private bool _isTracing;

    internal Func<string, int, Task<(IPStatus Status, IPAddress? Address, long RoundtripTime)>> TraceProbe { get; init; }
        = async (host, ttl) =>
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(host, 3000, new byte[32], new PingOptions(ttl, true));
            return (reply.Status, reply.Address, reply.RoundtripTime);
        };

    [RelayCommand]
    private async Task StartTrace()
    {
        if (IsTracing) return; IsTracing = true; TraceResult = "";
        try
        {
            var host = TraceHost.Trim();
            if (host.Length == 0) { TraceResult = "请输入目标主机"; return; }
            var sb = new StringBuilder(); sb.AppendLine($"路由追踪到 {host} (最多 30 跳)"); sb.AppendLine(new string('-', 40));
            for (int ttl = 1; ttl <= 30; ttl++)
            {
                try
                {
                    var reply = await TraceProbe(host, ttl);
                    sb.Append($"{ttl,2}  ");
                    if (reply.Status == IPStatus.Success || reply.Status == IPStatus.TtlExpired)
                        sb.AppendLine($"{reply.Address}  {reply.RoundtripTime}ms");
                    else if (reply.Status == IPStatus.TimedOut)
                        sb.AppendLine("* 请求超时");
                    else
                        sb.AppendLine($"* {reply.Status}");
                    if (reply.Status == IPStatus.Success) { sb.AppendLine(new string('-', 40)); sb.AppendLine("已到达目标"); break; }
                }
                catch (Exception ex) { sb.AppendLine($"{ttl,2}  * 错误: {ex.Message}"); break; }
                TraceResult = sb.ToString(); await Task.Delay(50);
            }
            TraceResult = sb.ToString();
        }
        catch (Exception ex) { TraceResult = $"路由追踪失败: {ex.Message}"; }
        finally { IsTracing = false; }
    }

    // ========== 4: 端口测试 ==========
    [ObservableProperty] private string _portHost = "github.com";
    [ObservableProperty] private string _port = "443";
    [ObservableProperty] private string _portResult = "";
    [ObservableProperty] private bool _isPortTesting;

    [RelayCommand]
    private async Task StartPort()
    {
        if (IsPortTesting) return; IsPortTesting = true; PortResult = "";
        try
        {
            if (!int.TryParse(Port, out var pn) || pn < 1 || pn > 65535) { PortResult = "端口号无效 (1-65535)"; return; }
            var host = PortHost.Trim();
            if (host.Length == 0) { PortResult = "请输入目标主机"; return; }
            var sb = new StringBuilder(); sb.AppendLine($"TCP 连接测试: {host}:{pn}"); sb.AppendLine(new string('-', 40));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(host, pn, cts.Token); sw.Stop();
                sb.AppendLine($"结果: 端口开放 (耗时 {sw.ElapsedMilliseconds}ms)");
            }
            catch (OperationCanceledException) { sb.AppendLine("结果: 连接超时"); }
            catch (Exception ex) { sw.Stop(); sb.AppendLine($"结果: 无法连接 ({ex.Message})"); }
            PortResult = sb.ToString();
        }
        catch (Exception ex) { PortResult = $"测试失败: {ex.Message}"; }
        finally { IsPortTesting = false; }
    }

    // ========== 5: MTU 探测 ==========
    [ObservableProperty] private string _mtuHost = "8.8.8.8";
    [ObservableProperty] private string _mtuResult = "";
    [ObservableProperty] private bool _isMtuProbing;

    internal Func<IPAddress, int, PingOptions, Task<IPStatus>> MtuProbe { get; init; }
        = async (ip, size, options) =>
        {
            using var ping = new Ping();
            return (await ping.SendPingAsync(ip, 2000, new byte[size], options)).Status;
        };

    [RelayCommand]
    private async Task StartMtu()
    {
        if (IsMtuProbing) return;
        IsMtuProbing = true;
        MtuResult = "";
        try
        {
            var host = MtuHost.Trim();
            if (host.Length == 0) { MtuResult = "请输入目标主机"; return; }
            using var dnsTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var ip = (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, dnsTimeout.Token)).FirstOrDefault();
            if (ip == null) { MtuResult = "目标没有可用的 IPv4 地址"; return; }

            var sb = new StringBuilder().AppendLine($"MTU 探测: {host}").AppendLine(new string('-', 40));
            const int MtuTtl = 64;
            const int headers = 20 + 8; // IPv4 和 ICMP Echo 首部
            var options = new PingOptions(MtuTtl, dontFragment: true);
            int lo = 68, hi = 1500, found = 0;
            while (lo <= hi)
            {
                var mid = (lo + hi) / 2;
                var status = await MtuProbe(ip, mid - headers, options);
                if (status == IPStatus.TimedOut) status = await MtuProbe(ip, mid - headers, options);
                if (status == IPStatus.Success) { found = mid; lo = mid + 1; }
                else if (status == IPStatus.PacketTooBig) hi = mid - 1;
                else
                {
                    var reason = status == IPStatus.TimedOut ? "请求超时" : status.ToString();
                    MtuResult = sb.AppendLine($"测试 MTU={mid}: {reason}，无法确认路径 MTU").ToString();
                    return;
                }
                sb.AppendLine($"测试 MTU={mid}: {(status == IPStatus.Success ? "通过" : "需要分片")}");
                MtuResult = sb.ToString();
                await Task.Delay(50);
            }
            sb.AppendLine(new string('-', 40));
            sb.AppendLine(found > 0
                ? $"路径 MTU = {found} bytes（ICMP 净荷 {found - headers} + {headers} 字节 IP/ICMP 头）"
                : "未找到可用 MTU");
            if (found == 1500) sb.AppendLine("已达到探测上限，实际路径 MTU 可能更大。");
            MtuResult = sb.ToString();
        }
        catch (OperationCanceledException) { MtuResult = "MTU 探测失败：解析目标超时"; }
        catch (Exception ex) { MtuResult = $"MTU 探测失败: {ex.Message}"; }
        finally { IsMtuProbing = false; }
    }

    // ========== 6: DNS 对比 ==========
    [ObservableProperty] private string _dnsCompResult = "";
    [ObservableProperty] private bool _isDnsComparing;

    internal Func<string, Task<(IPStatus Status, long RoundtripTime)>> DnsLatencyProbe { get; init; }
        = async server =>
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(server, 2000);
            return (reply.Status, reply.RoundtripTime);
        };

    [RelayCommand]
    private async Task StartDnsComp()
    {
        if (IsDnsComparing) return;
        IsDnsComparing = true;
        DnsCompResult = "";
        try
        {
            string[] servers = ["8.8.8.8", "114.114.114.114", "1.1.1.1", "223.5.5.5"];
            var sb = new StringBuilder();
            sb.AppendLine("DNS 服务器网络延迟对比");
            sb.AppendLine(new string('-', 40));
            foreach (var server in servers)
            {
                try
                {
                    var reply = await DnsLatencyProbe(server);
                    var result = reply.Status == IPStatus.Success
                        ? FormatPingTime(reply.RoundtripTime) : reply.Status.ToString();
                    sb.AppendLine($"{server,-16} ▶ {result}");
                }
                catch (Exception ex) { sb.AppendLine($"{server,-16} ▶ 失败 ({ex.Message})"); }
                DnsCompResult = sb.ToString();
            }
            sb.AppendLine(new string('-', 40));
            sb.AppendLine("此处显示 ICMP 往返时间。请使用 DNS 查询查看域名解析耗时。");
            DnsCompResult = sb.ToString();
        }
        finally { IsDnsComparing = false; }
    }

    // ========== 7: IP 归属 ==========
    [ObservableProperty] private string _geoIp = "8.8.8.8";
    [ObservableProperty] private string _geoResult = "";
    [ObservableProperty] private bool _isGeoQuerying;

    private static bool IsIpLiteral(string text) =>
        IPAddress.TryParse(text, out var address) &&
        (address.AddressFamily == AddressFamily.InterNetworkV6 || address.ToString() == text);

    [RelayCommand]
    private async Task StartGeo()
    {
        if (IsGeoQuerying) return;
        IsGeoQuerying = true;
        GeoResult = "";
        try
        {
            var ip = GeoIp.Trim();
            if (!IsIpLiteral(ip)) { GeoResult = "请输入有效的 IP 地址"; return; }
            var url = $"http://ip-api.com/json/{Uri.EscapeDataString(ip)}?lang=zh-CN&fields=status,message,country,regionName,city,isp,org,as,timezone";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var json = await _httpClient.GetStringAsync(url, cts.Token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string? Read(string key) => root.TryGetProperty(key, out var value) &&
                value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;

            if (Read("status") != "success")
            {
                GeoResult = $"查询失败: {Read("message") ?? "服务未返回有效结果"}";
                return;
            }
            (string Label, string Key)[] fields =
            [
                ("国家", "country"), ("地区", "regionName"), ("城市", "city"), ("ISP", "isp"),
                ("组织", "org"), ("AS号", "as"), ("时区", "timezone")
            ];
            var sb = new StringBuilder();
            sb.AppendLine($"IP 归属查询: {ip}");
            sb.AppendLine(new string('-', 40));
            var hasData = false;
            foreach (var (label, key) in fields)
            {
                var value = Read(key);
                hasData |= !string.IsNullOrEmpty(value);
                sb.AppendLine($"{label}: {(string.IsNullOrEmpty(value) ? "—" : value)}");
            }
            sb.AppendLine(new string('-', 40));
            sb.AppendLine("数据来源: ip-api.com (仅供个人参考)");
            GeoResult = hasData ? sb.ToString() : "查询失败: 服务未返回归属信息";
        }
        catch (OperationCanceledException) { GeoResult = "查询超时"; }
        catch (Exception ex) { GeoResult = $"查询失败: {ex.Message}"; }
        finally { IsGeoQuerying = false; }
    }

    // ========== 8: 公网 IP ==========
    [ObservableProperty] private string _publicIpResult = "";
    [ObservableProperty] private bool _isCheckingPublicIp;

    [RelayCommand]
    private async Task CheckPublicIp()
    {
        if (IsCheckingPublicIp) return; IsCheckingPublicIp = true; PublicIpResult = "";
        try
        {
            var sb = new StringBuilder(); sb.AppendLine("查询公网 IP"); sb.AppendLine(new string('-', 40));
            string[] apis = ["https://api.ipify.org", "https://myip.ipip.net", "https://ifconfig.me/ip"];
            foreach (var api in apis)
            {
                var host = new Uri(api).Host;
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    var text = (await _httpClient.GetStringAsync(api, cts.Token)).Trim();
                    // ipip.net 会附加中文来源信息；其余两个服务返回纯文本地址。
                    var address = text;
                    if (host == "myip.ipip.net" && text.StartsWith("当前 IP", StringComparison.OrdinalIgnoreCase))
                    {
                        var suffix = text["当前 IP".Length..].TrimStart(' ', ':', '：');
                        address = suffix.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    }
                    sb.AppendLine(IsIpLiteral(address) ? $"{host}: {text}" : $"{host}: 失败 (无有效 IP 地址)");
                }
                catch (OperationCanceledException) { sb.AppendLine($"{host}: 超时"); }
                catch (Exception ex) { sb.AppendLine($"{host}: 失败 ({ex.Message})"); }
                PublicIpResult = sb.ToString();
            }
            sb.AppendLine(new string('-', 40)); sb.AppendLine("多源验证，减少 CDN/代理干扰");
            PublicIpResult = sb.ToString();
        }
        catch (Exception ex) { PublicIpResult = $"查询失败: {ex.Message}"; }
        finally { IsCheckingPublicIp = false; }
    }

    // ========== 9: SSL 证书 ==========
    [ObservableProperty] private string _sslHost = "www.google.com";
    [ObservableProperty] private string _sslResult = "";
    [ObservableProperty] private bool _isSslChecking;

    internal static string DescribeValidity(DateTime from, DateTime to, DateTime now)
    {
        if (now < from) return "尚未生效";
        if (now >= to) return "已过期";
        var remaining = to - now;
        return $"剩余: {Math.Ceiling(remaining.TotalDays)} 天" + (remaining.TotalDays < 30 ? " ⚠ 即将到期" : "");
    }

    [RelayCommand]
    private async Task CheckSsl()
    {
        if (IsSslChecking) return;
        IsSslChecking = true;
        SslResult = "";
        try
        {
            var host = SslHost.Trim();
            var input = host.Contains("://", StringComparison.Ordinal) ? host : $"https://{host}";
            if (!Uri.TryCreate(input, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
                url.UserInfo.Length > 0 || url.Port < 1)
            {
                SslResult = "请输入有效的域名或 HTTPS 地址";
                return;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            SslResult = await CertificateLookup(url, timeout.Token);
        }
        catch (OperationCanceledException) { SslResult = "证书查询超时"; }
        catch (Exception ex) { SslResult = $"证书查询失败: {ex.Message}"; }
        finally { IsSslChecking = false; }
    }

    internal Func<Uri, CancellationToken, Task<string>> CertificateLookup { get; init; } = ReadCertificateAsync;

    private static async Task<string> ReadCertificateAsync(Uri url, CancellationToken ct)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(url.IdnHost, url.Port, ct);

        // 只读取用户指定主机的证书，不请求网页或跟随跳转。验证未通过时保留展示信息，
        // 同时让 TLS 握手按系统策略失败。
        string? details = null;
        var rejected = false;
        using var tls = new SslStream(tcp.GetStream(), false, (_, certificate, _, errors) =>
        {
            if (certificate == null) return false;
            details = FormatCertificate(url.IdnHost, certificate, errors);
            rejected = errors != SslPolicyErrors.None;
            return !rejected;
        });
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                { TargetHost = url.IdnHost }, ct);
        }
        catch (AuthenticationException) when (rejected)
        {
            // 系统已拒绝证书，仍可显示以上验证结果。
        }
        return details ?? "连接失败: 未收到服务器证书";
    }

    internal static string FormatCertificate(string host, X509Certificate certificate, SslPolicyErrors errors)
    {
        using var cert = new X509Certificate2(certificate.GetRawCertData());
        var sb = new StringBuilder().AppendLine($"SSL 证书: {host}").AppendLine(new string('-', 40));
        sb.AppendLine(errors == SslPolicyErrors.None ? "证书验证通过" : $"证书验证未通过: {errors}");
        sb.AppendLine($"颁发者: {cert.Issuer}");
        sb.AppendLine($"主题: {cert.Subject}");
        sb.AppendLine($"生效: {cert.NotBefore:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"到期: {cert.NotAfter:yyyy-MM-dd HH:mm}");
        sb.AppendLine(DescribeValidity(cert.NotBefore, cert.NotAfter, DateTime.Now));
        sb.AppendLine($"序列号: {cert.SerialNumber}");
        sb.AppendLine($"算法: {cert.SignatureAlgorithm.FriendlyName}");
        return sb.ToString();
    }

    // ========== 10: HTTP Header ==========
    [ObservableProperty] private string _headerUrl = "https://www.google.com";
    [ObservableProperty] private string _headerResult = "";
    [ObservableProperty] private bool _isHeaderChecking;

    [RelayCommand]
    private async Task CheckHeaders()
    {
        if (IsHeaderChecking) return; IsHeaderChecking = true; HeaderResult = "";
        try
        {
            var url = HeaderUrl.Trim();
            if (!IsHttpUrl(url)) { HeaderResult = "请输入有效的 HTTP 或 HTTPS 地址"; return; }
            var sb = new StringBuilder(); sb.AppendLine($"HTTP Header: {url}"); sb.AppendLine(new string('-', 40));
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var req = new HttpRequestMessage(HttpMethod.Head, url);
                using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                sb.AppendLine($"{(int)resp.StatusCode} {resp.ReasonPhrase}  (HTTP {resp.Version})");
                sb.AppendLine(new string('-', 40));
                foreach (var h in resp.Headers) { foreach (var v in h.Value) sb.AppendLine($"{h.Key}: {v}"); }
                foreach (var h in resp.Content.Headers) { foreach (var v in h.Value) sb.AppendLine($"{h.Key}: {v}"); }
                sb.AppendLine(new string('-', 40)); sb.AppendLine($"共 {resp.Headers.Count() + resp.Content.Headers.Count()} 个响应头");
            }
            catch (OperationCanceledException) { sb.AppendLine("请求超时"); }
            catch (Exception ex) { sb.AppendLine($"请求失败: {ex.Message}"); }
            HeaderResult = sb.ToString();
        }
        catch (Exception ex) { HeaderResult = $"查询失败: {ex.Message}"; }
        finally { IsHeaderChecking = false; }
    }

    // ========== 11: 子网计算 ==========
    [ObservableProperty] private string _subnetIp = "192.168.1.1";
    [ObservableProperty] private string _subnetMask = "255.255.255.0";
    [ObservableProperty] private string _subnetResult = "";

    [RelayCommand]
    private void CalcSubnet()
    {
        try
        {
            var address = SubnetIp.Trim();
            var maskText = SubnetMask.Trim();
            if (!IPAddress.TryParse(address, out var ip) || !IPAddress.TryParse(maskText, out var mask))
            {
                SubnetResult = "IP 地址或掩码格式无效";
                return;
            }
            if (ip.AddressFamily != AddressFamily.InterNetwork || mask.AddressFamily != AddressFamily.InterNetwork)
            {
                SubnetResult = "仅支持 IPv4";
                return;
            }
            // IPAddress.TryParse 也接受缩写、整数和八进制表示，可能把输入静默转换为另一地址。
            if (address != ip.ToString() || maskText != mask.ToString())
            {
                SubnetResult = "IP 地址或掩码格式无效，请输入四段十进制 IPv4 地址";
                return;
            }
            var m = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(mask.GetAddressBytes());
            if (!IsValidSubnetMask(m)) { SubnetResult = "无效的子网掩码：二进制位必须连续（如 255.255.255.0）"; return; }
            var cidr = MaskToCidr(m);
            var network = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes()) & m;
            var last = network | ~m;
            // RFC 3021 的点对点 /31 可使用两个端点，/32 仅有一个主机地址。
            var hasBroadcast = cidr < 31;
            var hosts = hasBroadcast ? last - network - 1 : last - network + 1;
            static string Format(uint value) =>
                $"{value >> 24}.{(value >> 16) & 255}.{(value >> 8) & 255}.{value & 255}";

            var sb = new StringBuilder();
            sb.AppendLine($"子网计算: {ip}/{cidr}");
            sb.AppendLine(new string('-', 40));
            sb.AppendLine($"网络地址: {Format(network)}");
            sb.AppendLine($"广播地址: {(hasBroadcast ? Format(last) : "无")}");
            sb.AppendLine($"子网掩码: {mask} (/{cidr})");
            sb.AppendLine($"可用主机: {hosts}");
            sb.AppendLine($"IP 范围: {Format(network)} ~ {Format(last)}");
            sb.AppendLine(new string('-', 40));
            if (cidr == 32) sb.AppendLine("单个主机地址 (子网掩码 /32)");
            else if (cidr == 31) sb.AppendLine($"可用范围: {Format(network)} ~ {Format(last)} (点对点 /31，RFC 3021)");
            else sb.AppendLine($"可用范围: {Format(network + 1)} ~ {Format(last - 1)}");
            if (cidr == 0) sb.AppendLine("提示: /0 (0.0.0.0) 为默认路由掩码，覆盖全部 IPv4（约 42.9 亿地址），通常不用于实际子网划分。");
            SubnetResult = sb.ToString();
        }
        catch (Exception ex) { SubnetResult = $"计算失败: {ex.Message}"; }
    }

    /// <summary>判断 32 位 IPv4 掩码是否为连续的 1…10…0 形式（含边界 /0 与 /32）。BUG-SUBNET-005。</summary>
    internal static bool IsValidSubnetMask(uint mask)
    {
        uint hostBits = ~mask;                     // 主机位取反后应是 0…01…1（低位连续的 1）
        return (hostBits & (hostBits + 1)) == 0;   // 仅当 hostBits = 2^k-1 时成立；全 1=/0、全 0=/32 均放行
    }

    /// <summary>对已通过 <see cref="IsValidSubnetMask"/> 的连续掩码计算 CIDR 前缀长度（0–32）。</summary>
    internal static uint MaskToCidr(uint mask)
    {
        uint cidr = 0;
        for (uint tm = mask; tm != 0; tm <<= 1)
            if ((tm & 0x80000000u) != 0) cidr++;
        return cidr;
    }

    // ========== 12: 带宽换算 ==========
    [ObservableProperty] private string _bwMbps = "100";
    [ObservableProperty] private string _bwResult = "";

    [RelayCommand]
    private void CalcBandwidth()
    {
        try
        {
            if (!double.TryParse(BwMbps, out var mbps)) { BwResult = "请输入有效数字"; return; }
            // BUG-BW-004：0 / 负数 / NaN / ∞ 会导致 double 除零显示“∞ 秒”或负耗时，必须在换算前拒绝；
            // 仅含空白的输入被解析为 0 也在此一并拦下。
            if (mbps <= 0 || double.IsNaN(mbps) || double.IsInfinity(mbps)) { BwResult = "请输入大于 0 的有效带宽数值（Mbps）"; return; }
            // 先乘后除可能产生本可避免的中间溢出。极端正数还可能使耗时溢出。
            var kilobytes = mbps * 125;
            var seconds = 800 / mbps;
            if (!double.IsFinite(kilobytes) || !double.IsFinite(seconds))
            {
                BwResult = "带宽超出可换算范围，请输入有效的 Mbps 数值";
                return;
            }
            var sb = new StringBuilder(); sb.AppendLine($"带宽换算: {mbps} Mbps"); sb.AppendLine(new string('-', 40));
            sb.AppendLine($"= {mbps / 8:F2} MB/s"); sb.AppendLine($"= {kilobytes:F1} KB/s");
            sb.AppendLine($"= {mbps / 1000:F4} Gbps"); sb.AppendLine($"= {kilobytes:F0} KBps");
            sb.AppendLine(new string('-', 40)); sb.AppendLine($"100 MB 文件 ≈ {seconds:F1} 秒");
            BwResult = sb.ToString();
        }
        catch (Exception ex) { BwResult = $"换算失败: {ex.Message}"; }
    }

    // ========== 13: 时间戳 ==========
    [ObservableProperty] private string _tsInput = DateTimeOffset.Now.ToUnixTimeMilliseconds().ToString();
    [ObservableProperty] private string _tsResult = "";

    [RelayCommand]
    private void ConvertTimestamp()
    {
        var input = TsInput?.Trim() ?? "";
        var milliseconds = input.EndsWith("ms", StringComparison.OrdinalIgnoreCase);
        var hasUnit = input.EndsWith("s", StringComparison.OrdinalIgnoreCase);
        var number = milliseconds ? input[..^2] : hasUnit ? input[..^1] : input;
        DateTimeOffset value;
        string label;
        if (input.Length == 0)
        {
            value = DateTimeOffset.Now;
            label = "当前";
        }
        else if (long.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp))
        {
            // 按绝对值区分常见的秒和毫秒输入，避免对 long.MinValue 求绝对值。
            try
            {
                value = milliseconds || (!hasUnit && timestamp is <= -100_000_000_000 or >= 100_000_000_000)
                    ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp)
                    : DateTimeOffset.FromUnixTimeSeconds(timestamp);
            }
            catch (ArgumentOutOfRangeException)
            {
                TsResult = "转换失败：时间戳超出有效范围";
                return;
            }
            label = "时间戳 → 日期";
        }
        else if (DateTimeOffset.TryParse(input, CultureInfo.InvariantCulture,
                     DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out value))
        {
            label = "日期 → 时间戳";
        }
        else
        {
            TsResult = "转换失败：请输入 Unix 秒、毫秒或有效日期（如 2024-01-01 08:00:00 +08:00）";
            return;
        }

        TsResult = string.Create(CultureInfo.InvariantCulture,
            $"{label}: {value:yyyy-MM-dd HH:mm:ss.fff}\n时区: {value:zzz}\n秒级: {value.ToUnixTimeSeconds()}\n毫秒: {value.ToUnixTimeMilliseconds()}");
    }

    // ========== 14: 文本哈希 ==========
    [ObservableProperty] private string _hashInput = "";
    [ObservableProperty] private string _hashResult = "";

    [RelayCommand]
    private void CalcHash()
    {
        try
        {
            if (string.IsNullOrEmpty(HashInput)) { HashResult = "请输入文本"; return; }
            var bytes = Encoding.UTF8.GetBytes(HashInput);
            var sb = new StringBuilder(); sb.AppendLine($"文本哈希 (长度={HashInput.Length})"); sb.AppendLine(new string('-', 40));
            sb.AppendLine($"MD5:    {BytesToHex(MD5.HashData(bytes))}");
            sb.AppendLine($"SHA1:   {BytesToHex(SHA1.HashData(bytes))}");
            sb.AppendLine($"SHA256: {BytesToHex(SHA256.HashData(bytes))}");
            HashResult = sb.ToString();
        }
        catch (Exception ex) { HashResult = $"哈希失败: {ex.Message}"; }
    }
    private static string BytesToHex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    // ========== 15: Base64 ==========
    [ObservableProperty] private string _b64Input = "";
    [ObservableProperty] private string _b64Result = "";

    [RelayCommand]
    private void EncodeBase64()
    {
        try
        {
            if (string.IsNullOrEmpty(B64Input)) { B64Result = "请输入文本"; return; }
            var sb = new StringBuilder();
            sb.AppendLine($"Base64 编码:"); sb.AppendLine(Convert.ToBase64String(Encoding.UTF8.GetBytes(B64Input)));
            sb.AppendLine(); sb.AppendLine($"Base64 解码:");
            try { sb.AppendLine(new UTF8Encoding(false, true).GetString(Convert.FromBase64String(B64Input))); }
            catch (FormatException) { sb.AppendLine("(无法解码：Base64 格式无效)"); }
            catch (DecoderFallbackException) { sb.AppendLine("(无法解码为 UTF-8 文本)"); }
            B64Result = sb.ToString();
        }
        catch (Exception ex) { B64Result = $"转换失败: {ex.Message}"; }
    }

    // ========== 16: UUID 生成 ==========
    [ObservableProperty] private int _uuidCount = 3;
    [ObservableProperty] private string _uuidResult = "";

    [RelayCommand]
    private void GenUuid(string? quantity)
    {
        try
        {
            var n = UuidCount;
            if (quantity != null && !int.TryParse(quantity, out n))
            {
                UuidResult = "请输入有效的整数数量";
                return;
            }
            n = Math.Clamp(n, 1, 50);
            var sb = new StringBuilder(); sb.AppendLine($"UUID 生成 (×{n})");
            for (int i = 0; i < n; i++) sb.AppendLine(Guid.NewGuid().ToString("D"));
            UuidResult = sb.ToString();
        }
        catch (Exception ex) { UuidResult = $"生成失败: {ex.Message}"; }
    }

    // ========== 17: NAT 检测 ==========
    [ObservableProperty] private string _natResult = "";
    [ObservableProperty] private bool _isNatDetecting;
    [ObservableProperty] private string _customStunServer = "";

    [RelayCommand]
    private async Task DetectNat()
    {
        if (IsNatDetecting) return;
        IsNatDetecting = true;
        NatResult = "";
        try
        {
            NatResult = await _natDetection.DetectAsync(CustomStunServer, text => NatResult = text, CancellationToken.None);
        }
        catch (OperationCanceledException) { NatResult = "检测已取消"; }
        catch (Exception ex) { NatResult = $"检测失败: {ex.Message}"; }
        finally { IsNatDetecting = false; }
    }
}
