using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// 批次 D 架构守卫：exe 同级 wwwroot 的旧兜底实现（会自动释放内嵌资源并把旧文件永久压在新版本上）
/// 已经删除，源码里不允许再被加回来。
/// 只扫描代码目录；<c>docs/qa/**</c> 是历史缺陷记录，不参与本约束。
/// </summary>
public class DeadCodeRemovalTests
{
    private static readonly Regex DeadMembers =
        new(@"\b(DefaultIndexHtml|EnsureWwwRoot|ExtractEmbeddedWwwRoot)\b", RegexOptions.Compiled);

    [Fact]
    public void Legacy_wwwroot_fallback_members_are_gone_from_src_and_tests()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();

        foreach (var folder in new[] { Path.Combine("src", "NetSpeedTest"), "tests" })
        {
            var directory = Path.Combine(root, folder);
            if (!Directory.Exists(directory)) continue;

            foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                // 跳过 SDK 生成的中间目录（bin/obj），它们不是源文件。
                var relative = Path.GetRelativePath(root, file);
                if (relative.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                    || relative.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                    continue;

                // 守卫文件自身要写出这些名字，跳过它。
                if (Path.GetFileName(file) == "DeadCodeRemovalTests.cs") continue;

                foreach (Match match in DeadMembers.Matches(File.ReadAllText(file)))
                    offenders.Add($"{relative}: {match.Value}");
            }
        }

        Assert.True(offenders.Count == 0,
            "已删除的 wwwroot 兜底成员又出现了：" + string.Join(", ", offenders));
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
