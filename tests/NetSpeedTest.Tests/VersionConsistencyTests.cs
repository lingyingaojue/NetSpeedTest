using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NetSpeedTest.Helpers;
using NetSpeedTest.Services;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// 版本号一致性回归测试。
/// 版本号唯一来源是 NetSpeedTest.csproj 的 &lt;Version&gt;；
/// UA、关于页、Web 控制台都从程序集读取，避免发布时漏改其中一处。
/// </summary>
public class VersionConsistencyTests
{
    private static string ProjectFilePath()
        => ReadmeAssertions.SourceFile(Path.Combine("NetSpeedTest.csproj"));

    private static string DeclaredVersion()
    {
        var text = File.ReadAllText(ProjectFilePath());
        var match = Regex.Match(text, @"<Version>\s*([^<\s]+)\s*</Version>");
        if (!match.Success) throw new InvalidOperationException("<Version> not found in csproj");
        return match.Groups[1].Value;
    }

    [Fact]
    public void AppVersion_short_matches_csproj_version()
    {
        Assert.Equal(DeclaredVersion(), AppVersion.Short);
    }

    [Fact]
    public void AppVersion_short_is_semver_like()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+$", AppVersion.Short);
    }

    [Fact]
    public void AppVersion_display_has_v_prefix()
    {
        Assert.Equal("v" + AppVersion.Short, AppVersion.Display);
    }

    [Fact]
    public void AppVersion_user_agent_embeds_the_version()
    {
        Assert.Equal($"NetSpeedTest/{AppVersion.Short}", AppVersion.UserAgent);
    }

    [Fact]
    public void AppVersion_never_contains_build_metadata()
    {
        // InformationalVersion 可能是 "1.4.2+<commit>"，展示与 UA 都不能带 "+"。
        Assert.DoesNotContain("+", AppVersion.Short, StringComparison.Ordinal);
    }

    [Fact]
    public void WebConsole_injects_version_placeholder()
    {
        var html = System.Text.Encoding.UTF8.GetBytes(
            "<html><head><meta name=\"nst-version\" content=\"" + WebServerService.VersionPlaceholder + "\" />" +
            "<meta name=\"nst-token\" content=\"" + WebServerService.TokenPlaceholder + "\" /></head></html>");

        var result = System.Text.Encoding.UTF8.GetString(WebServerService.InjectSessionToken(html));

        Assert.DoesNotContain(WebServerService.VersionPlaceholder, result, StringComparison.Ordinal);
        Assert.DoesNotContain(WebServerService.TokenPlaceholder, result, StringComparison.Ordinal);
        Assert.Contains($"content=\"{AppVersion.Short}\"", result, StringComparison.Ordinal);
        Assert.Contains(WebServerService.SessionToken, result, StringComparison.Ordinal);
    }

    [Fact]
    public void WebConsole_placeholder_is_not_a_valid_version_literal()
    {
        // 占位符必须明显不可能被误认为真实版本号。
        Assert.Contains("%%", WebServerService.VersionPlaceholder, StringComparison.Ordinal);
    }

    [Fact]
    public void Shipped_wwwroot_indexhtml_has_no_hardcoded_version_literal()
    {
        // 静态资源里不应残留形如 v1.4.x 的硬编码版本号（占位符除外）。
        var path = FindWwwRootIndex();
        var html = File.ReadAllText(path);

        Assert.Contains(WebServerService.VersionPlaceholder, html, StringComparison.Ordinal);
        var literals = Regex.Matches(html, @"v\d+\.\d+\.\d+");
        Assert.True(literals.Count == 0,
            $"{path} still contains hardcoded version literal(s): {string.Join(", ", literals.Select(m => m.Value))}");
    }

    [Fact]
    public void Shipped_aboutpage_has_no_hardcoded_version_badge()
    {
        var path = FindSourceFile(Path.Combine("Views", "AboutWindow.xaml"));
        var xaml = File.ReadAllText(path);

        // 徽标改为绑定 VersionBadge，不应再有 V1.x.y 字面量。
        var literals = Regex.Matches(xaml, @"""V\d+\.\d+\.\d+""");
        Assert.True(literals.Count == 0,
            $"{path} still hardcodes a version badge: {string.Join(", ", literals.Select(m => m.Value))}");
    }

    [Fact]
    public void Shipped_aboutpage_changelog_tops_out_at_the_current_version()
    {
        var path = FindSourceFile(Path.Combine("Views", "AboutWindow.xaml.cs"));
        var source = File.ReadAllText(path);

        var first = Regex.Match(source, @"new ChangelogEntry\(""(V[\d.]+)""");
        Assert.True(first.Success, "no ChangelogEntry found");
        Assert.Equal("V" + AppVersion.Short, first.Groups[1].Value);
    }

    [Fact]
    public void Shipped_aboutpage_dropped_the_1_3_6_entry()
    {
        var path = FindSourceFile(Path.Combine("Views", "AboutWindow.xaml.cs"));
        Assert.DoesNotContain("V1.3.6", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Changelog_documents_the_current_version_and_drops_legacy_entries()
    {
        var path = FindSourceFile("CHANGELOG.md");
        var text = File.ReadAllText(path);

        Assert.Contains($"## V{AppVersion.Short} ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## V1.4.4 ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## V1.4.3 ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## V1.4.2 ", text, StringComparison.Ordinal);
        Assert.DoesNotContain("## V1.3.6", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Changelog_surfaces_keep_only_the_latest_version()
    {
        var aboutPath = FindSourceFile(Path.Combine("Views", "AboutWindow.xaml.cs"));
        var aboutVersions = Regex.Matches(File.ReadAllText(aboutPath), @"new ChangelogEntry\(""(V[\d.]+)""")
            .Select(m => m.Groups[1].Value)
            .ToList();

        var changelogPath = FindSourceFile("CHANGELOG.md");
        var changelogText = File.ReadAllText(changelogPath).Replace("\r\n", "\n");
        var changelogVersions = Regex.Matches(changelogText, @"(?m)^## (V[\d.]+) ")
            .Select(m => m.Groups[1].Value)
            .ToList();

        var landingPath = FindSourceFile("index.html");
        var landingVersions = Regex.Matches(File.ReadAllText(landingPath), @"<span class=""version-tag"">v([\d.]+)</span>")
            .Select(m => "V" + m.Groups[1].Value)
            .ToList();

        var surfaces = new[]
        {
            ("AboutWindow.xaml.cs", aboutVersions),
            ("CHANGELOG.md", changelogVersions),
            ("index.html", landingVersions),
        };

        foreach (var (name, versions) in surfaces)
        {
            Assert.True(versions.Count == 1,
                $"{name} should keep exactly the latest changelog version, found {versions.Count}: {string.Join(", ", versions)}");
            Assert.Equal("V" + AppVersion.Short, versions[0]);
        }

        Assert.Equal(aboutVersions, changelogVersions);
        Assert.Equal(aboutVersions, landingVersions);
    }

    [Fact]
    public void Current_version_guide_and_bilingual_notes_match_the_desktop_release()
    {
        var guide = ReadmeAssertions.ReadSourceFile("安装与使用说明.md");
        Assert.Contains($"/releases/tag/{AppVersion.Display}", guide);
        Assert.Contains($"`{AppVersion.Short}.0`", guide);
        Assert.Contains("NetSpeedTest.exe.sha256", guide);
        Assert.Contains(".portable-data", guide);
        var about = ReadmeAssertions.ReadSourceFile("Views/AboutWindow.xaml.cs");
        var notes = ReadmeAssertions.ReadSourceFile("CHANGELOG.md");
        var date = Assert.Single(Regex.Matches(about, @"new ChangelogEntry\(""V[\d.]+"", ""([\d-]+)""")).Groups[1].Value;
        Assert.Contains($"## V{AppVersion.Short} ({date})", notes);
        Assert.Contains("### 中文", notes);
        Assert.Contains("### English", notes);
        var keys = Regex.Matches(about, @"""(Dlg_Release\w+)""").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(5, keys.Distinct().Count());
        foreach (var language in new[] { "zh-CN", "en-US" })
        {
            var dictionary = System.Xml.Linq.XDocument.Load(FindSourceFile($"Languages/Dialogs/{language}.xaml"));
            var xKey = System.Xml.Linq.XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
            foreach (var key in keys)
            {
                var text = Assert.Single(dictionary.Root!.Elements(), e => (string?)e.Attribute(xKey) == key).Value;
                Assert.False(string.IsNullOrWhiteSpace(text));
                Assert.Contains("- " + text, notes);
            }
        }
    }

    private static string FindWwwRootIndex()
        => ReadmeAssertions.SourceFile(Path.Combine("wwwroot", "index.html"));

    /// <summary>
    /// 统一的仓库源文件定位（见 <see cref="ReadmeAssertions.SourceFile"/>），
    /// 兼容根文件、src/NetSpeedTest 源码、docs 官网与 tests 目录。
    /// </summary>
    private static string FindSourceFile(string relative)
        => ReadmeAssertions.SourceFile(relative);
}
