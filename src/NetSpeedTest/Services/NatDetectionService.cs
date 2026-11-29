using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace NetSpeedTest.Services;

/// <summary>一个可探测的 STUN 服务器。</summary>
internal sealed record NatServer(string Host, int Port, string Label);

/// <summary>
/// NAT 检测参数。生产默认值面向真实网络；测试可通过对象初始化器/with 表达式注入
/// loopback 服务器与极短超时，从而完全离线地覆盖卡死、超时与分类路径。
/// </summary>
internal sealed record NatDetectionOptions
{
    public IReadOnlyList<NatServer> Servers { get; init; } = NatDetectionService.DefaultServers;
    public TimeSpan DnsTimeout { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan StunBatchTimeout { get; init; } = TimeSpan.FromSeconds(2.5);
    public TimeSpan HttpTimeout { get; init; } = TimeSpan.FromSeconds(2.5);
    public TimeSpan HairpinTimeout { get; init; } = TimeSpan.FromSeconds(1.5);
    public TimeSpan TcpTimeout { get; init; } = TimeSpan.FromSeconds(1.5);
    public TimeSpan OverallTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public Uri PublicIpUrl { get; init; } = new("https://api.ipify.org");
    public bool ProbeHairpin { get; init; } = true;
    public bool ProbeTcp { get; init; } = true;
}

/// <summary>映射行为：仅凭多个服务器是否观察到同一映射端口来判定。</summary>
internal enum NatMappingBehavior
{
    Unknown = 0,
    Cone = 1,
    Symmetric = 2
}

/// <summary>NAT 分类结果（纯数据，便于单测）。</summary>
internal readonly record struct NatAnalysis(
    bool? BehindNat,
    NatMappingBehavior Behavior,
    bool? PortPreserved,
    IPAddress? PublicIp,
    int? MappedPort);

/// <summary>
/// NAT 类型检测编排服务。
///
/// 旧实现把网络逻辑写在 ViewModel 里，且使用无超时的 <c>UdpClient.ReceiveAsync()</c>，
/// STUN 服务器不回包时整个检测永远挂起。本服务把协议细节交给 <see cref="StunProbe"/>，
/// 在这里保证：
/// 1. 所有阶段都有明确超时，整体再套一层总时限；
/// 2. 多个服务器共享同一个本地源端口，映射行为判定才有意义；
/// 3. 无论成功、失败还是超时，都输出最终结论，UI 的「检测中...」必然结束。
/// </summary>
internal sealed class NatDetectionService
{
    // 默认服务器：Google/Cloudflare 面向国际网络，芒果TV/哔哩哔哩补充国内可达性。
    internal static readonly IReadOnlyList<NatServer> DefaultServers = new[]
    {
        new NatServer("stun.l.google.com", 19302, "Google"),
        new NatServer("stun.cloudflare.com", 3478, "Cloudflare"),
        new NatServer("stun.hitv.com", 3478, "芒果TV"),
        new NatServer("stun.chat.bilibili.com", 3478, "哔哩哔哩")
    };

    private readonly HttpClient _httpClient;

    internal NatDetectionService(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    /// <summary>按用户输入选择服务器；空输入使用默认列表，非法输入立即返回错误报告。</summary>
    internal Task<string> DetectAsync(string? customServer, Action<string>? onUpdate, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(customServer))
            return DetectAsync(new NatDetectionOptions(), onUpdate, ct);

        return TryParseServer(customServer, out var server)
            ? DetectAsync(new NatDetectionOptions { Servers = new[] { server } }, onUpdate, ct)
            : Task.FromResult(BuildInvalidServerReport(onUpdate));
    }

    /// <summary>执行一次完整的 NAT 检测；返回值同时通过 <paramref name="onUpdate"/> 流式输出。</summary>
    internal async Task<string> DetectAsync(NatDetectionOptions options, Action<string>? onUpdate, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(options);

        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(Clamp(options.OverallTimeout));
        var token = overall.Token;

        var sb = new StringBuilder();
        void Append(string line)
        {
            sb.AppendLine(line);
            onUpdate?.Invoke(sb.ToString());
        }

        var localIps = new List<IPAddress>();
        var results = new List<StunProbeResult>();
        IReadOnlyList<IPEndPoint> mapped = Array.Empty<IPEndPoint>();
        IPAddress? httpIp = null;
        var localPort = 0;
        var timedOut = false;

        Append("══════ NAT 类型检测 ══════");
        Append("");

        try
        {
            localIps = GetLocalIPv4Addresses();
            if (localIps.Count == 0)
            {
                Append("本机 IPv4: 未检测到");
                Append("未检测到 IPv4 地址，无法进行 STUN 探测");
            }
            else
            {
                Append($"本机 IPv4: {string.Join(", ", localIps.Take(4))}");

                // ipify 与 STUN 并行，互不阻塞；HTTP 失败只影响交叉验证一行。
                var httpIpTask = FetchPublicIpAsync(options, token);

                Append("--- 公网 IP 验证 ---");
                Append($"STUN 服务器: {string.Join(", ", options.Servers.Select(s => s.Label))}");

                var resolved = await Task.WhenAll(
                    options.Servers.Select(s => ResolveServerAsync(s, options.DnsTimeout, token)));
                var available = resolved.Where(r => r.Endpoint != null).ToList();
                foreach (var missing in resolved.Where(r => r.Endpoint == null))
                    Append($"{missing.Server.Label,-10} ▶ DNS 解析失败");

                if (available.Count > 0)
                {
                    using var socket = StunProbe.CreateUdpSocket(out localPort);
                    var endpoints = available.Select(r => r.Endpoint!).ToArray();
                    results = (await StunProbe.QueryManyAsync(socket, endpoints, options.StunBatchTimeout, token)).ToList();
                    mapped = results
                        .Where(r => r.Status == StunProbeStatus.Success && r.Mapped != null)
                        .Select(r => r.Mapped!)
                        .ToList();

                    foreach (var result in results)
                    {
                        var label = available.First(r => r.Endpoint!.Equals(result.Server)).Server.Label;
                        Append(result.Status switch
                        {
                            StunProbeStatus.Success when result.Mapped != null => $"{label,-10} → {result.Mapped}",
                            StunProbeStatus.SendFailed => $"{label,-10} ▶ 发送失败",
                            _ => $"{label,-10} ▶ 超时"
                        });
                    }

                    httpIp = await WaitForPublicIpAsync(httpIpTask, options, token);
                    AppendPublicIpSummary(Append, httpIp, mapped);
                    Append("");
                    if (mapped.Count == 0)
                        Append("STUN 全部不可达，无法判断 NAT 类型（请确认 UDP 出站 3478/19302 未被防火墙拦截）");
                    AppendPortAndMappingSections(Append, mapped, localPort);
                    AppendFilterSection(Append);

                    Append("--- Hairpin 自返 ---");
                    if (options.ProbeHairpin && mapped.Count > 0)
                    {
                        try
                        {
                            var supported = await StunProbe.ProbeHairpinAsync(
                                socket, mapped[0], Clamp(options.HairpinTimeout), token);
                            Append(supported ? "✓ 支持 Hairpin（自返地址可达）" : "✗ 不支持 Hairpin（未收到自返报文）");
                        }
                        catch (OperationCanceledException)
                        {
                            // 只剩总时限取消会走到这里；交给外层统一标记超时。
                            throw;
                        }
                        catch (Exception ex)
                        {
                            Append($"⚠ Hairpin 测试失败: {ex.Message}");
                        }
                    }
                    else
                    {
                        Append(mapped.Count == 0 ? "— 无 STUN 映射，跳过" : "— 已跳过");
                    }

                    Append("");
                    Append("--- STUN TCP ---");
                    await AppendTcpSectionAsync(Append, options, results, token);
                }
                else
                {
                    httpIp = await WaitForPublicIpAsync(httpIpTask, options, token);
                    AppendPublicIpSummary(Append, httpIp, mapped);
                    Append("");
                    Append("STUN 全部不可达，无法判断 NAT 类型（请确认 UDP 出站 3478/19302 未被防火墙拦截）");
                    Append("");
                    AppendPortAndMappingSections(Append, mapped, localPort);
                    AppendFilterSection(Append);

                    Append("--- Hairpin 自返 ---");
                    Append("— 无 STUN 映射，跳过");
                    Append("");
                    Append("--- STUN TCP ---");
                    Append("— 无可用服务器，跳过");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // 外部主动取消：交给 ViewModel 标记「检测已取消」。
            throw;
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
        }
        catch (Exception ex)
        {
            Append($"检测异常: {ex.Message}");
        }

        Append("");
        Append("══════ 综合结论 ══════");
        AppendConclusion(Append, Classify(localIps, results, httpIp, localPort));
        if (timedOut)
            Append($"⚠ 检测超时（{Math.Max(1, (int)options.OverallTimeout.TotalSeconds)}s 限制），以上为已完成部分");

        return sb.ToString();
    }

    /// <summary>
    /// 纯分类逻辑：出口 IP 与本机 IPv4 对比判断是否位于 NAT 后；多服务器映射端口
    /// 一致为锥形、不一致为对称型；只有一个映射时明确无法判断。
    /// </summary>
    internal static NatAnalysis Classify(
        IReadOnlyList<IPAddress> localIps,
        IReadOnlyList<StunProbeResult> results,
        IPAddress? httpIp,
        int localPort)
    {
        var mapped = (results ?? Array.Empty<StunProbeResult>())
            .Where(r => r.Status == StunProbeStatus.Success && r.Mapped != null)
            .Select(r => r.Mapped!)
            .ToList();

        var publicIp = mapped.Count > 0 ? mapped[0].Address : httpIp;
        bool? behindNat = null;
        if (publicIp != null && localIps != null && localIps.Count > 0)
            behindNat = !localIps.Any(ip => ip.Equals(publicIp));

        var behavior = NatMappingBehavior.Unknown;
        if (mapped.Count >= 2)
        {
            var distinctPorts = mapped.Select(m => m.Port).Distinct().Count();
            behavior = distinctPorts == 1 ? NatMappingBehavior.Cone : NatMappingBehavior.Symmetric;
        }

        bool? portPreserved = mapped.Count == 0
            ? null
            : mapped.All(m => m.Port == localPort);
        int? mappedPort = mapped.Count > 0 ? mapped[0].Port : null;

        return new NatAnalysis(behindNat, behavior, portPreserved, publicIp, mappedPort);
    }

    /// <summary>解析自定义 STUN 服务器：允许 host 或 host:port，缺省端口 3478。</summary>
    internal static bool TryParseServer(string? raw, out NatServer server)
    {
        server = null!;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var text = raw.Trim();
        if (text.Contains(':'))
        {
            var separator = text.LastIndexOf(':');
            var host = text[..separator];
            var portText = text[(separator + 1)..];
            if (host.Length == 0 || host.Contains(':') || host.Any(c => char.IsWhiteSpace(c))) return false;
            if (!int.TryParse(portText, out var port) || port is < 1 or > 65535) return false;
            server = new NatServer(host, port, "自定义");
            return true;
        }

        if (text.Any(c => char.IsWhiteSpace(c))) return false;
        server = new NatServer(text, 3478, "自定义");
        return true;
    }

    private sealed record ResolvedServer(NatServer Server, IPEndPoint? Endpoint);

    private static async Task<ResolvedServer> ResolveServerAsync(
        NatServer server, TimeSpan timeout, CancellationToken ct)
    {
        if (IPAddress.TryParse(server.Host, out var literal))
        {
            return new ResolvedServer(
                server,
                literal.AddressFamily == AddressFamily.InterNetwork ? new IPEndPoint(literal, server.Port) : null);
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(server.Host, ct)
                .WaitAsync(Clamp(timeout), ct);
            var ipv4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return new ResolvedServer(server, ipv4 != null ? new IPEndPoint(ipv4, server.Port) : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return new ResolvedServer(server, null);
        }
    }

    private async Task<IPAddress?> FetchPublicIpAsync(NatDetectionOptions options, CancellationToken ct)
    {
        try
        {
            var text = (await _httpClient.GetStringAsync(options.PublicIpUrl, ct)
                .WaitAsync(Clamp(options.HttpTimeout), ct)).Trim();
            return IPAddress.TryParse(text, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork
                ? ip
                : null;
        }
        catch
        {
            // 出口 IP 只用于交叉验证，任何失败都不能影响 STUN 检测。
            return null;
        }
    }

    private static async Task<IPAddress?> WaitForPublicIpAsync(
        Task<IPAddress?> task, NatDetectionOptions options, CancellationToken ct)
    {
        try
        {
            return await task.WaitAsync(Clamp(options.HttpTimeout), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static List<IPAddress> GetLocalIPv4Addresses()
    {
        var result = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                try
                {
                    foreach (var unicast in ni.GetIPProperties().UnicastAddresses)
                    {
                        var address = unicast.Address;
                        if (address.AddressFamily != AddressFamily.InterNetwork) continue;
                        if (IPAddress.IsLoopback(address)) continue;
                        if (!result.Contains(address)) result.Add(address);
                    }
                }
                catch
                {
                    // 单个网卡的属性读取失败不影响其他网卡。
                }
            }
        }
        catch
        {
            // 枚举失败时走 DNS 回退。
        }

        if (result.Count == 0)
        {
            try
            {
                foreach (var address in Dns.GetHostAddresses(Dns.GetHostName()))
                {
                    if (address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(address)) continue;
                    if (!result.Contains(address)) result.Add(address);
                }
            }
            catch
            {
                // 无本机 IPv4 时检测仍会给出「无法判断」结论。
            }
        }

        return result;
    }

    private static void AppendPublicIpSummary(
        Action<string> append, IPAddress? httpIp, IReadOnlyList<IPEndPoint> mapped)
    {
        append($"ipify.org:  {(httpIp != null ? httpIp.ToString() : "—")}");
        append(mapped.Count > 0
            ? $"STUN 公网:  {mapped[0].Address}:{mapped[0].Port}"
            : "STUN 公网:  —");
        if (httpIp != null && mapped.Count > 0)
            append(httpIp.Equals(mapped[0].Address) ? "✓ 两方一致" : "⚠ IP 地址不一致");
    }

    private static void AppendPortAndMappingSections(
        Action<string> append, IReadOnlyList<IPEndPoint> mapped, int localPort)
    {
        append("--- 端口保留 ---");
        if (mapped.Count == 0 || localPort == 0)
        {
            append("— 无 STUN 映射，无法判断");
        }
        else
        {
            foreach (var endpoint in mapped)
            {
                var delta = endpoint.Port - localPort;
                append(delta == 0
                    ? $"本地端口 {localPort} → {endpoint.Address}:{endpoint.Port} ✓ 端口保留"
                    : $"本地端口 {localPort} → {endpoint.Address}:{endpoint.Port} ✗ 端口被改 (△{delta})");
            }
            append(mapped.All(m => m.Port == localPort) ? "端口保留: ✓" : "端口保留: ✗");
        }

        append("");
        append("--- 映射行为 ---");
        var ipCount = mapped.Select(m => m.Address).Distinct().Count();
        var portCount = mapped.Select(m => m.Port).Distinct().Count();
        append($"映射 IP 数: {ipCount}{(ipCount == 0 ? "" : ipCount == 1 ? "（始终一致 ✓）" : "（多次变化 ⚠）")}");
        append($"映射端口数: {portCount}{(portCount == 0 ? "" : portCount == 1 ? "（始终一致 ✓）" : $"（共 {portCount} 种）")}");
        if (mapped.Count >= 2)
            append(portCount == 1
                ? "映射行为: 锥形（跨服务器映射一致）"
                : "映射行为: 对称型（跨服务器映射不同）");
        else if (mapped.Count == 1)
            append("映射行为: 无法判断（仅 1 个映射）");
        else
            append("映射行为: 无法判断（无 STUN 映射）");
        append("");
    }

    private static void AppendFilterSection(Action<string> append)
    {
        append("--- 过滤行为 ---");
        append("⚠ CHANGE-REQUEST 已被 RFC 5389 废弃，现代 STUN 不支持全锥/受限区分");
        append("");
    }

    private static async Task AppendTcpSectionAsync(
        Action<string> append,
        NatDetectionOptions options,
        IReadOnlyList<StunProbeResult> results,
        CancellationToken ct)
    {
        if (!options.ProbeTcp)
        {
            append("— 已跳过");
            return;
        }

        IPEndPoint? target = results
            .Where(r => r.Status == StunProbeStatus.Success)
            .Select(r => r.Server)
            .FirstOrDefault()
            ?? results.Select(r => r.Server).FirstOrDefault();
        if (target == null)
        {
            append("— 无可用服务器，跳过");
            return;
        }

        try
        {
            var tcp = await StunProbe.QueryTcpAsync(target, Clamp(options.TcpTimeout), ct);
            if (tcp == null)
            {
                append("⚠ STUN TCP 超时或不可用");
                return;
            }

            append($"TCP 公网 IP: {tcp.Address}:{tcp.Port}");
            var udpIp = results
                .Where(r => r.Status == StunProbeStatus.Success && r.Mapped != null)
                .Select(r => r.Mapped!.Address)
                .FirstOrDefault();
            append(udpIp != null && udpIp.Equals(tcp.Address) ? "✓ TCP/UDP 映射一致" : "⚠ TCP/UDP 映射不同");
        }
        catch (OperationCanceledException)
        {
            // QueryTcpAsync 只在总时限取消时抛出；本方法负责把它交回外层标记超时。
            throw;
        }
        catch (Exception ex)
        {
            append($"⚠ STUN TCP 不可用: {ex.Message}");
        }
    }

    private static void AppendConclusion(Action<string> append, NatAnalysis analysis)
    {
        append($"NAT 状态: {analysis.BehindNat switch
        {
            true => "位于 NAT 后面",
            false => "公网直连（无 NAT）",
            null => "无法判断"
        }}");
        append($"NAT 类型: {analysis.Behavior switch
        {
            NatMappingBehavior.Cone => "锥形（映射稳定）",
            NatMappingBehavior.Symmetric => "对称型（映射不稳定）",
            _ => "无法判断（映射样本不足）"
        }}");
        if (analysis.PublicIp != null && analysis.MappedPort != null)
            append($"映射 IP: {analysis.PublicIp}:{analysis.MappedPort}");
        else if (analysis.PublicIp != null)
            append($"出口 IP: {analysis.PublicIp}");
        append("═══════════════════════");
    }

    private static string BuildInvalidServerReport(Action<string>? onUpdate)
    {
        var sb = new StringBuilder();
        void Append(string line)
        {
            sb.AppendLine(line);
            onUpdate?.Invoke(sb.ToString());
        }

        Append("══════ NAT 类型检测 ══════");
        Append("");
        Append("自定义 STUN 服务器格式无效：应为 host 或 host:port（端口 1–65535）");
        Append("");
        Append("══════ 综合结论 ══════");
        Append("NAT 状态: 无法判断（STUN 服务器配置无效）");
        Append("NAT 类型: 无法判断（STUN 服务器配置无效）");
        Append("═══════════════════════");
        return sb.ToString();
    }

    private static TimeSpan Clamp(TimeSpan value)
        => value > TimeSpan.Zero ? value : TimeSpan.FromMilliseconds(1);
}
