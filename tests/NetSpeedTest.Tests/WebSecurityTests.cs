using System.Net;
using System.Text;
using System.Threading;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Web;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// B2 (F-01 / FN-06) 回归测试：会话令牌、写操作判定与 HTML 令牌注入。
/// 目的：局域网/浏览器跨源请求不能在没有令牌的情况下触发测速或删除数据。
/// </summary>
public class WebSecurityTests
{
    [Fact]
    public void SessionToken_is_generated_and_not_guessable()
    {
        var token = WebServerService.SessionToken;

        Assert.False(string.IsNullOrWhiteSpace(token));
        // 32 字节随机数的十六进制表示 = 64 个字符。
        Assert.Equal(64, token.Length);
        Assert.All(token, c => Assert.True(Uri.IsHexDigit(c), $"unexpected character '{c}' in token"));
    }

    [Fact]
    public void IsTokenValid_accepts_the_session_token()
    {
        Assert.True(WebSecurity.IsTokenValid(WebServerService.SessionToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0")]
    [InlineData("not-the-token")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public void IsTokenValid_rejects_anything_else(string? provided)
    {
        Assert.False(WebSecurity.IsTokenValid(provided));
    }

    [Fact]
    public void IsTokenValid_is_case_sensitive()
    {
        var lowered = WebServerService.SessionToken.ToLowerInvariant();
        Assert.False(WebSecurity.IsTokenValid(lowered));
    }

    [Fact]
    public void IsTokenValid_rejects_prefix_and_extension_of_real_token()
    {
        var token = WebServerService.SessionToken;
        Assert.False(WebSecurity.IsTokenValid(token[..^1]));
        Assert.False(WebSecurity.IsTokenValid(token + "0"));
    }

    [Theory]
    [InlineData("POST", true)]
    [InlineData("post", true)]
    [InlineData("DELETE", true)]
    [InlineData("delete", true)]
    [InlineData("PUT", true)]
    [InlineData("PATCH", true)]
    [InlineData("GET", false)]
    [InlineData("HEAD", false)]
    [InlineData("OPTIONS", false)]
    [InlineData(null, false)]
    public void IsStateChangingMethod_flags_writes_only(string? method, bool expected)
    {
        Assert.Equal(expected, WebSecurity.IsStateChangingMethod(method));
    }

    [Fact]
    public void IsLoopbackRequest_recognises_ipv4_ipv6_and_mapped_loopback()
    {
        Assert.True(WebSecurity.IsLoopbackRequest(new IPEndPoint(IPAddress.Loopback, 1234)));
        Assert.True(WebSecurity.IsLoopbackRequest(new IPEndPoint(IPAddress.IPv6Loopback, 1234)));
        Assert.True(WebSecurity.IsLoopbackRequest(new IPEndPoint(IPAddress.Parse("::ffff:127.0.0.1"), 1234)));
        Assert.True(WebSecurity.IsLoopbackRequest(new IPEndPoint(IPAddress.Parse("127.5.5.5"), 1234)));
    }

    [Fact]
    public void IsLoopbackRequest_rejects_lan_and_null_endpoints()
    {
        Assert.False(WebSecurity.IsLoopbackRequest(new IPEndPoint(IPAddress.Parse("192.168.1.50"), 1234)));
        Assert.False(WebSecurity.IsLoopbackRequest(new IPEndPoint(IPAddress.Parse("8.8.8.8"), 1234)));
        Assert.False(WebSecurity.IsLoopbackRequest(null));
    }

    [Fact]
    public void InjectSessionToken_replaces_placeholder_with_session_token()
    {
        var html = Encoding.UTF8.GetBytes(
            "<html><head><meta name=\"nst-token\" content=\"" + WebServerService.TokenPlaceholder + "\" /></head></html>");

        var result = Encoding.UTF8.GetString(WebServerService.InjectSessionToken(html));

        Assert.DoesNotContain(WebServerService.TokenPlaceholder, result, StringComparison.Ordinal);
        Assert.Contains(WebServerService.SessionToken, result, StringComparison.Ordinal);
    }

    [Fact]
    public void InjectSessionToken_injects_meta_when_placeholder_absent()
    {
        // M10：用户自定义覆盖页通常没有占位符，也必须拿到令牌，否则写操作 403。
        var html = Encoding.UTF8.GetBytes("<html><head><title>t</title></head><body>no placeholder here</body></html>");

        var result = Encoding.UTF8.GetString(WebServerService.InjectSessionToken(html));

        Assert.DoesNotContain(WebServerService.TokenPlaceholder, result, StringComparison.Ordinal);
        var headEnd = result.IndexOf("</head>", StringComparison.Ordinal);
        var metaAt = result.IndexOf("name=\"nst-token\"", StringComparison.Ordinal);
        Assert.True(metaAt > 0 && metaAt < headEnd, "令牌 meta 必须插在 <head> 内");
        Assert.Contains(WebServerService.SessionToken, result, StringComparison.Ordinal);
    }

    [Fact]
    public void ShouldRejectWrite_allows_loopback_write_without_token()
    {
        // 回环（本机浏览器）写操作免令牌。
        Assert.False(WebSecurity.ShouldRejectWrite("POST", isLoopback: true, isRemoteAllowed: true, token: null));
        Assert.False(WebSecurity.ShouldRejectWrite("DELETE", isLoopback: true, isRemoteAllowed: true, token: ""));
    }

    [Fact]
    public void ShouldRejectWrite_rejects_non_loopback_write_without_token()
    {
        Assert.True(WebSecurity.ShouldRejectWrite("POST", isLoopback: false, isRemoteAllowed: true, token: null));
        Assert.True(WebSecurity.ShouldRejectWrite("DELETE", isLoopback: false, isRemoteAllowed: true, token: "nope"));
    }

    [Fact]
    public void ShouldRejectWrite_allows_non_loopback_write_with_valid_token()
    {
        Assert.False(WebSecurity.ShouldRejectWrite("POST", isLoopback: false, isRemoteAllowed: true,
            token: WebServerService.SessionToken));
    }

    [Fact]
    public void ShouldRejectWrite_allows_non_loopback_reads()
    {
        Assert.False(WebSecurity.ShouldRejectWrite("GET", isLoopback: false, isRemoteAllowed: true, token: null));
        Assert.False(WebSecurity.ShouldRejectWrite("HEAD", isLoopback: false, isRemoteAllowed: true, token: null));
    }

    [Fact]
    public void ShouldRejectWrite_rejects_remote_outside_local_subnet()
    {
        // 网段不允许时，连读请求也拒绝（与旧实现的网段门槛一致）。
        Assert.True(WebSecurity.ShouldRejectWrite("GET", isLoopback: false, isRemoteAllowed: false,
            token: WebServerService.SessionToken));
        Assert.True(WebSecurity.ShouldRejectWrite("POST", isLoopback: true, isRemoteAllowed: false, token: null));
    }

    [Fact]
    public void ErrorPayload_never_leaks_internal_details()
    {
        // 错误响应文案必须是固定的分类信息，不能包含异常/路径/netsh 输出。
        foreach (var status in new[] { 400, 401, 403, 500 })
        {
            var payload = WebSecurity.ErrorPayload(status);
            var json = System.Text.Json.JsonSerializer.Serialize(payload);

            foreach (var marker in new[] { "netsh", "\\", "C:", "Exception", "at NetSpeedTest" })
                Assert.DoesNotContain(marker, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ShippedIndexHtml_declares_token_and_version_meta()
    {
        // 随包首页来自内嵌资源（用户覆盖目录不存在时），升级后立即生效。
        Assert.True(StaticAssetResolver.TryResolve(null, "index.html", out var bytes, out var source));
        Assert.Equal(StaticAssetSource.Embedded, source);

        var html = Encoding.UTF8.GetString(bytes!);

        // 令牌/版本占位符留在模板里，运行期由 InjectSessionToken 替换为本次会话值。
        Assert.Contains("name=\"nst-token\"", html, StringComparison.Ordinal);
        Assert.Contains(WebServerService.TokenPlaceholder, html, StringComparison.Ordinal);
        Assert.Contains("name=\"nst-version\"", html, StringComparison.Ordinal);
        Assert.Contains(WebServerService.VersionPlaceholder, html, StringComparison.Ordinal);
        // 前端脚本/样式随包提供。
        Assert.Contains("/assets/web.js", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedWebJs_merges_token_header_and_has_no_bare_fetch()
    {
        Assert.True(StaticAssetResolver.TryResolve(null, "assets/web.js", out var bytes, out var source));
        Assert.Equal(StaticAssetSource.Embedded, source);

        var js = Encoding.UTF8.GetString(bytes!);

        // api() 封装必须合并会话令牌头，且所有 /api 调用都经封装发起。
        Assert.Contains("X-NST-Token", js, StringComparison.Ordinal);
        Assert.Contains("api(\"/api/test/start\"", js, StringComparison.Ordinal);
        Assert.DoesNotContain("fetch(\"/api", js, StringComparison.Ordinal);
        Assert.DoesNotContain("fetch('/api", js, StringComparison.Ordinal);
    }
}
