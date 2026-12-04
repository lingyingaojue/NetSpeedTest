using System.IO;
using System.Text;
using NetSpeedTest.Services.Web;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// P2-2/P2-3 回归：静态资源只允许两级——用户覆盖目录 → 内嵌资源。
/// exe 同级 wwwroot 这一层已删除（评审 M9），否则旧文件会永久压过新版本。
/// </summary>
public sealed class StaticAssetResolverTests : IDisposable
{
    private readonly TempDirectory _tempDir;
    private readonly string _overrideRoot;

    public StaticAssetResolverTests()
    {
        _tempDir = TestPaths.CreateTempDirectory("nst-assets-");
        _overrideRoot = Path.Combine(_tempDir.Path, "wwwroot");
    }

    public void Dispose() => _tempDir.Dispose();

    [Fact]
    public void Override_file_wins_over_embedded()
    {
        Directory.CreateDirectory(_overrideRoot);
        File.WriteAllText(Path.Combine(_overrideRoot, "index.html"), "<html><body>override-marker</body></html>");

        Assert.True(StaticAssetResolver.TryResolve(_overrideRoot, "index.html", out var bytes, out var source));

        Assert.Equal(StaticAssetSource.Override, source);
        var html = Encoding.UTF8.GetString(bytes!);
        Assert.Contains("override-marker", html, System.StringComparison.Ordinal);
        Assert.DoesNotContain("NetSpeedTest", html, System.StringComparison.Ordinal);
    }

    [Fact]
    public void Falls_back_to_embedded_when_override_absent()
    {
        // 覆盖目录不存在也要能打开网页：升级后立即用新内嵌页面。
        Assert.True(StaticAssetResolver.TryResolve(_overrideRoot, "index.html", out var bytes, out var source));

        Assert.Equal(StaticAssetSource.Embedded, source);
        Assert.NotNull(bytes);
        var html = Encoding.UTF8.GetString(bytes!);
        Assert.Contains("<!doctype html", html, System.StringComparison.OrdinalIgnoreCase);

        // 随包的其余资源同样走内嵌兜底（资源名 = NetSpeedTest.wwwroot.<路径用点连接>）。
        foreach (var asset in new[] { "assets/web.js", "assets/web.css", "assets/app.png" })
        {
            Assert.True(StaticAssetResolver.TryResolve(_overrideRoot, asset, out var assetBytes, out var assetSource), asset);
            Assert.Equal(StaticAssetSource.Embedded, assetSource);
            Assert.NotEmpty(assetBytes!);
        }
    }

    [Fact]
    public void Unknown_file_returns_false()
    {
        Directory.CreateDirectory(_overrideRoot);

        Assert.False(StaticAssetResolver.TryResolve(_overrideRoot, "assets/does-not-exist.js", out var bytes, out var source));
        Assert.Null(bytes);
        Assert.Equal(StaticAssetSource.None, source);

        // 覆盖目录里的空子目录也不算命中。
        Directory.CreateDirectory(Path.Combine(_overrideRoot, "assets"));
        Assert.False(StaticAssetResolver.TryResolve(_overrideRoot, "assets", out _, out var dirSource));
        Assert.Equal(StaticAssetSource.None, dirSource);
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("assets/../../secret.txt")]
    [InlineData("..\\secret.txt")]
    [InlineData("./index.html")]
    [InlineData("assets//web.js")]
    [InlineData("")]
    public void Rejects_parent_directory_traversal_and_malformed_paths(string relativePath)
    {
        Directory.CreateDirectory(_overrideRoot);
        File.WriteAllText(Path.Combine(_tempDir.Path, "secret.txt"), "top-secret");

        Assert.False(StaticAssetResolver.TryResolve(_overrideRoot, relativePath, out var bytes, out var source));
        Assert.Null(bytes);
        Assert.Equal(StaticAssetSource.None, source);
    }

    [Theory]
    [InlineData("/index.html")]
    [InlineData("/assets/web.js")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("\\\\server\\share\\index.html")]
    public void Rejects_absolute_and_rooted_paths(string relativePath)
    {
        Directory.CreateDirectory(_overrideRoot);

        Assert.False(StaticAssetResolver.TryResolve(_overrideRoot, relativePath, out var bytes, out var source));
        Assert.Null(bytes);
        Assert.Equal(StaticAssetSource.None, source);
    }
}
