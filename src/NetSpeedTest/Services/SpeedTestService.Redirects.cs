using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using NetSpeedTest.Models;
using NetSpeedTest.Services.Net;

namespace NetSpeedTest.Services;

public partial class SpeedTestService
{
    internal const int MaxSpeedTestRedirects = 3;

    /// <summary>
    /// F-05：解析重定向目标。相对 Location 按当前请求 URI 解析，非 http/https 一律拒绝。
    /// </summary>

    internal static bool TryResolveRedirect(Uri current, string? location, out Uri next)
    {
        next = null!;
        if (string.IsNullOrWhiteSpace(location)) return false;
        if (!Uri.TryCreate(current, location, out var resolved)) return false;
        if (resolved.Scheme != Uri.UriSchemeHttp && resolved.Scheme != Uri.UriSchemeHttps) return false;
        next = resolved;
        return true;
    }

    /// <summary>
    /// F-05：手动逐跳跟随重定向，每一跳都用公网校验（HTTP 状态码 + 地址 + 端口白名单）。
    /// 自动重定向已关闭，否则一次 302 就能跳到 127.0.0.1 / 169.254.169.254 绕过校验。
    /// </summary>

    internal static async Task<HttpResponseMessage> SendWithValidatedRedirectsAsync(
        HttpClient client, string url, TimeSpan perRequestTimeout, CancellationToken ct)
    {
        for (var hop = 0; ; hop++)
        {
            ct.ThrowIfCancellationRequested();

            using var hopCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hopCts.CancelAfter(perRequestTimeout);

            var request = new HttpRequestMessage(HttpMethod.Get, url);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, hopCts.Token);

            if (!IsRedirectStatusCode(response.StatusCode)) return response;

            var location = response.Headers.Location?.ToString();
            response.Dispose();

            if (hop >= MaxSpeedTestRedirects)
                throw new HttpRequestException($"Too many redirects (limit {MaxSpeedTestRedirects})");

            if (!TryResolveRedirect(new Uri(url), location, out var next))
                throw new HttpRequestException("Redirect target is missing or not a valid http/https URL");

            var allowed = await TargetValidator(next.ToString(), ct);
            if (!allowed)
                throw new HttpRequestException($"Redirect target rejected: {next}");

            url = next.ToString();
        }
    }

    /// <summary>
    /// 重定向目标的公网校验器，默认使用 WebServerService 的 SSRF 校验，可在测试中替换。
    /// </summary>

    internal static Func<string, CancellationToken, Task<bool>> TargetValidator { get; set; } =
        async (url, ct) => (await TargetSafetyValidator.ResolvePublicHttpTargetAsync(url, ct)).IsAllowed;

    internal static bool IsRedirectStatusCode(HttpStatusCode status)
        => status == HttpStatusCode.MovedPermanently
           || status == HttpStatusCode.Found
           || status == HttpStatusCode.SeeOther
           || status == HttpStatusCode.TemporaryRedirect
           || status == HttpStatusCode.PermanentRedirect
           || (int)status == 300
           || (int)status == 305;

    /// <summary>
    /// 出口客户端解析核心逻辑（无网络依赖，供单测覆盖）。
    /// </summary>
}
