using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// P1-2 架构守卫：服务层不允许再反向依赖界面。
/// 除主题/语言两个服务（它们本身就是界面资源的管理者）外，
/// <c>Services/**</c> 里不得出现宿主 ViewModel、WPF Application 或 Dispatcher 编组。
/// </summary>
public class ServicesLayerIsolationTests
{
    /// <summary>主题/语言服务本身的职责就是操作 WPF 资源字典，不在守卫范围内。</summary>
    private static readonly HashSet<string> AllowedFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "ThemeService.cs",
        "LocalizationService.cs"
    };

    private static readonly Regex Forbidden =
        new(@"MainViewModel|Application\.Current|\bDispatcher\b|System\.Windows\.Threading", RegexOptions.Compiled);

    [Fact]
    public void Services_do_not_reference_the_ui_layer()
    {
        var root = RepositoryRoot();
        var servicesDir = Path.Combine(root, "src", "NetSpeedTest", "Services");
        Assert.True(Directory.Exists(servicesDir), $"缺少目录：{servicesDir}");

        var offenders = new List<string>();
        foreach (var file in Directory.EnumerateFiles(servicesDir, "*.cs", SearchOption.AllDirectories))
        {
            if (AllowedFiles.Contains(Path.GetFileName(file))) continue;

            foreach (Match match in Forbidden.Matches(File.ReadAllText(file)))
                offenders.Add($"{Path.GetRelativePath(root, file)}: {match.Value}");
        }

        Assert.True(offenders.Count == 0,
            "服务层出现界面依赖（应改走 IAppHost / UiThread）：" + string.Join(", ", offenders));
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetSpeedTest.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("NetSpeedTest.sln not found above " + AppContext.BaseDirectory);
    }
}
