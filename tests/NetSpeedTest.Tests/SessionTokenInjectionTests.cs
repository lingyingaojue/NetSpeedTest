using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NetSpeedTest.Services;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// M10 回归：用户自定义覆盖页没有占位符时也必须拿到会话令牌，
/// 否则局域网设备的写操作（启动/停止测速、保存设置）会被 403。
/// 同时保证响应里不会残留 <c>%%NST_*%%</c> 字面量。
/// </summary>
public class SessionTokenInjectionTests
{
    private static string Inject(string html)
        => Encoding.UTF8.GetString(WebServerService.InjectSessionToken(Encoding.UTF8.GetBytes(html)));

    [Fact]
    public void Replaces_placeholders_with_session_values()
    {
        var html = """
        <html><head>
          <meta name="nst-token" content="%%NST_TOKEN%%" />
          <meta name="nst-version" content="%%NST_VERSION%%" />
        </head><body><span id="v">v%%NST_VERSION%%</span></body></html>
        """;

        var result = Inject(html);

        Assert.DoesNotContain(WebServerService.TokenPlaceholder, result, StringComparison.Ordinal);
        Assert.DoesNotContain(WebServerService.VersionPlaceholder, result, StringComparison.Ordinal);
        Assert.Contains(WebServerService.SessionToken, result, StringComparison.Ordinal);
        // 版本占位符出现两处，都要被替换。
        Assert.DoesNotContain("%%NST_VERSION%%", result, StringComparison.Ordinal);
        Assert.Contains($"v{NetSpeedTest.Helpers.AppVersion.Short}", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Inserts_meta_inside_head_when_absent()
    {
        var result = Inject("<html><head><title>custom</title></head><body>hi</body></html>");

        var headEnd = result.IndexOf("</head>", StringComparison.Ordinal);
        var tokenMeta = result.IndexOf("name=\"nst-token\"", StringComparison.Ordinal);
        var versionMeta = result.IndexOf("name=\"nst-version\"", StringComparison.Ordinal);
        var headStart = result.IndexOf("<head>", StringComparison.Ordinal);

        Assert.True(headStart >= 0 && headEnd > headStart, "输入应保留 head");
        Assert.InRange(tokenMeta, headStart, headEnd);
        Assert.InRange(versionMeta, headStart, headEnd);
        Assert.Contains($"content=\"{WebServerService.SessionToken}\"", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Overwrites_existing_meta_content_without_duplicating()
    {
        var html = """
        <html><head>
          <meta charset="utf-8" />
          <meta name="nst-token" content="stale-token" />
          <meta name="nst-version" content="0.0.0" />
        </head><body></body></html>
        """;

        var result = Inject(html);

        Assert.DoesNotContain("stale-token", result, StringComparison.Ordinal);
        Assert.DoesNotContain("0.0.0", result, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(result, "name=\"nst-token\"", RegexOptions.IgnoreCase).Cast<Match>());
        Assert.Single(Regex.Matches(result, "name=\"nst-version\"", RegexOptions.IgnoreCase).Cast<Match>());
        Assert.Contains($"content=\"{WebServerService.SessionToken}\"", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Leaves_no_placeholder_literals_for_pages_without_placeholders()
    {
        var result = Inject("<html><body><script>var x = 1;</script></body></html>");

        Assert.DoesNotContain("%%NST_", result, StringComparison.Ordinal);
        // 没有 <head> 也要把 meta 插进去（退化为插到 <html> 之后）。
        Assert.Contains("name=\"nst-token\"", result, StringComparison.Ordinal);
        Assert.Contains("name=\"nst-version\"", result, StringComparison.Ordinal);
    }
}
