using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using NetSpeedTest.Services;

namespace NetSpeedTest.Services.Net;

/// <summary>
/// 测速目标安全校验（F-05）：端口白名单、私网/保留地址判定、DNS 解析与整体放行判断。
/// 从 <c>WebServerService</c> 原样迁出，测速引擎与网页层共用同一份 SSRF 规则（P1-2）。
/// </summary>
internal static class TargetSafetyValidator
{
    /// <summary>允许测速使用的目标端口白名单。</summary>
    internal static readonly int[] AllowedSpeedTestPorts = { 80, 443 };

    /// <summary>目标主机是否是公网 HTTP(S) 地址。</summary>
    internal static async Task<bool> IsPublicHttpUrlAsync(string url)
    {
        return (await ResolvePublicHttpTargetAsync(url, CancellationToken.None)).IsAllowed;
    }

    /// <summary>
    /// 解析并校验测速目标。要求 http/https、端口在白名单内、主机名解析出的
    /// 所有地址都是公网地址。解析失败的地址按拒绝处理。
    /// </summary>
    internal static async Task<(bool IsAllowed, IPAddress[] Addresses)> ResolvePublicHttpTargetAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return (false, Array.Empty<IPAddress>());
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return (false, Array.Empty<IPAddress>());
        if (Array.IndexOf(AllowedSpeedTestPorts, uri.Port) < 0) return (false, Array.Empty<IPAddress>());
        if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            return (false, Array.Empty<IPAddress>());

        if (IPAddress.TryParse(uri.Host, out var literal))
            return (!IsPrivateIp(literal), new[] { literal });

        IPAddress[] addrs;
        try
        {
            using var dnsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dnsCts.CancelAfter(TimeSpan.FromSeconds(3));
            addrs = await Dns.GetHostAddressesAsync(uri.Host, dnsCts.Token);
        }
        catch (Exception ex)
        {
            Logger.Log($"DNS resolve for speed test target failed ({uri.Host}): {ex.Message}");
            return (false, Array.Empty<IPAddress>());
        }

        if (addrs.Length == 0) return (false, Array.Empty<IPAddress>());
        foreach (var addr in addrs)
            if (IsPrivateIp(addr)) return (false, addrs);

        return (true, addrs);
    }

    /// <summary>
    /// SSRF 黑名单。覆盖回环、RFC1918、链路本地、CGNAT、IETF 协议分配、
    /// 基准测试、文档与组播/保留段，以及 IPv6 唯一本地、链路本地与组播。
    /// </summary>
    internal static bool IsPrivateIp(IPAddress ip)
    {
        if (ip == null) return true;
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.IsIPv4MappedToIPv6) return IsPrivateIp(ip.MapToIPv4());

        var b = ip.GetAddressBytes();
        if (b.Length == 4)
        {
            return b[0] == 0                                   // 0.0.0.0/8    "this network"
                || b[0] == 10                                  // 10.0.0.0/8
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)   // 100.64.0.0/10 CGNAT
                || (b[0] == 127)                               // 127.0.0.0/8
                || (b[0] == 169 && b[1] == 254)                // 169.254.0.0/16
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)   // 172.16.0.0/12
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)     // 192.0.0.0/24
                || (b[0] == 192 && b[1] == 168)                // 192.168.0.0/16
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19)) // 198.18.0.0/15
                || b[0] >= 224;                                // 224.0.0.0/4 组播 + 240.0.0.0/4 保留
        }

        if (b.Length == 16)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
            if (b[0] == 0xfc || b[0] == 0xfd) return true;    // fc00::/7 唯一本地地址
            if (b[0] == 0xfe && (b[1] & 0xc0) == 0x80) return true; // fe80::/10（兜底）
        }

        return false;
    }
}
