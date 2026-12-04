using System;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace NetSpeedTest.Services.Web;

/// <summary>
/// 网页会话安全（F-01/FN-06/FN-07）：令牌生成与比对、回环判定、写操作判定、对外错误文案。
/// 从 <c>WebServerService</c> 原样迁出，供 Web 层各处共用一份实现（P1-2）。
/// </summary>
internal static class WebSecurity
{
    /// <summary>写操作（POST/DELETE）必须携带的会话令牌请求头名称。</summary>
    internal const string TokenHeaderName = "X-NST-Token";

    /// <summary>每次启动生成的随机会话令牌。回环访问免校验，非回环写操作必须携带。</summary>
    internal static readonly string SessionToken = GenerateSessionToken();

    private static string GenerateSessionToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes);
    }

    /// <summary>恒定时间比较，避免通过响应时间侧信道逐字节猜测令牌。</summary>
    internal static bool IsTokenValid(string? provided)
    {
        if (string.IsNullOrEmpty(provided)) return false;
        var expected = Encoding.UTF8.GetBytes(SessionToken);
        var actual = Encoding.UTF8.GetBytes(provided);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>判断请求是否来自回环地址。</summary>
    internal static bool IsLoopbackRequest(IPEndPoint? endpoint)
    {
        if (endpoint == null) return false;
        var address = endpoint.Address;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        return IPAddress.IsLoopback(address);
    }

    /// <summary>需要令牌校验的写操作方法。</summary>
    internal static bool IsStateChangingMethod(string? method)
        => string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase)
           || string.Equals(method, "DELETE", StringComparison.OrdinalIgnoreCase)
           || string.Equals(method, "PUT", StringComparison.OrdinalIgnoreCase)
           || string.Equals(method, "PATCH", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 路由前的统一写请求鉴权：网段不允许，或「非回环 + 写方法 + 令牌无效」→ 应拒绝（403）。
    /// HTTP 入口（WebServerService）与 API 分派层（WebApiDispatcher）共用这一份判断，
    /// 保证「非 API 的写请求」同样先 403、而不是落到 404。
    /// </summary>
    internal static bool ShouldRejectWrite(string? method, bool isLoopback, bool isRemoteAllowed, string? token)
    {
        if (!isRemoteAllowed) return true;
        return !isLoopback && IsStateChangingMethod(method) && !IsTokenValid(token);
    }

    /// <summary>统一的错误响应文案：对外只暴露分类信息，细节写入日志，避免泄露内部实现。</summary>
    internal static object ErrorPayload(int statusCode) => statusCode switch
    {
        400 => new { error = "Bad Request", message = "The request could not be processed" },
        401 => new { error = "Unauthorized", message = "A valid session token is required" },
        403 => new { error = "Forbidden", message = "Remote IP is not in a local subnet" },
        500 => new { error = "Internal Server Error", message = "The request could not be completed" },
        _ => new { error = "Request Failed", message = "The request could not be processed" }
    };
}
