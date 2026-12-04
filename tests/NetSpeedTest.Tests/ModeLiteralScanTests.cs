using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// P2-4 架构守卫：测速模式的判断必须走 <see cref="NetSpeedTest.Models.TestMode"/>，
/// Services / ViewModels 里不允许再出现拿中文字符串比较模式的地方
/// （中文值只允许出现在 ToTestType/ToDirection 的映射实现里）。
/// </summary>
public class ModeLiteralScanTests
{
    private static readonly Regex QuotedModeLiteral = new("\"(下载|上传|双向)\"", RegexOptions.Compiled);

    [Fact]
    public void Services_and_viewmodels_do_not_use_mode_chinese_literals()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();

        foreach (var folder in new[] { "Services", "ViewModels" })
        {
            var directory = Path.Combine(root, "src", "NetSpeedTest", folder);
            Assert.True(Directory.Exists(directory), $"缺少目录：{directory}");

            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                foreach (Match match in QuotedModeLiteral.Matches(text))
                    offenders.Add($"{folder}/{Path.GetFileName(file)}: {match.Value}");
            }
        }

        Assert.True(offenders.Count == 0,
            "发现用中文字符串判断测速模式的代码（应改用 TestMode 枚举）：" + string.Join(", ", offenders));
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
