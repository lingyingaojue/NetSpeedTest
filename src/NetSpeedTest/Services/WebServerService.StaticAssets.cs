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

public partial class WebServerService
{
    internal const string TokenPlaceholder = "%%NST_TOKEN%%";

    /// <summary>
    /// index.html 中用于注入版本号的占位符，版本号唯一来源为程序集版本。
    /// </summary>

    internal const string VersionPlaceholder = "%%NST_VERSION%%";

    /// <summary>
    /// 请求级超时，防止慢连接长期占用 RequestGate。
    /// </summary>

    internal static string SessionToken => WebSecurity.SessionToken;

    /// <summary>
    /// 请求级取消：超时后中止本次响应，避免不再需要的连接继续占用资源。
    /// </summary>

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
