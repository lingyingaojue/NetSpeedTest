using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// Regression guards for the native installer packaging scripts. These do not
/// replace the real install probe; they pin the two filesystem behaviours that
/// a successful compile alone cannot prove.
/// </summary>
public class InstallerPackagingTests
{
    private static string RepositoryFile(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { FindRepoRoot() }.Concat(parts).ToArray()));

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "NetSpeedTest.sln")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
    }

    [Fact]
    public void Generated_install_list_creates_parent_directories_for_nested_runtime_files()
    {
        var script = RepositoryFile("tools", "publish", "build-installer.ps1");

        Assert.Contains("Split-Path -Parent $relative", script, StringComparison.Ordinal);
        Assert.Contains("NSIS File /oname does not create intermediate directories itself.", script, StringComparison.Ordinal);
        Assert.Contains("CreateDirectory \"$INSTDIR\\{0}\"", script, StringComparison.Ordinal);
        Assert.Contains("File \"/oname={0}\" \"${{APP_STAGE}}\\{0}\"", script, StringComparison.Ordinal);
        var createAt = script.IndexOf("CreateDirectory \"$INSTDIR\\{0}\"", StringComparison.Ordinal);
        var fileAt = script.IndexOf("File \"/oname={0}\"", StringComparison.Ordinal);
        Assert.True(createAt >= 0 && fileAt > createAt, "子目录必须在写入其中的运行文件之前创建；否则本地化资源与本地运行库会被静默漏装。");

        Assert.Contains("Sort-Object Length -Descending", script, StringComparison.Ordinal);
        Assert.Contains("RMDir \"$INSTDIR\\{0}\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("RMDir /r", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Remove-Item -LiteralPath $stage -Recurse", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Uninstaller_is_explicitly_removed_but_never_recursively_deletes_the_install_directory()
    {
        var script = RepositoryFile("tools", "publish", "installer.nsi");
        var commands = string.Join("\n", script.Split('\n').Where(line => !line.TrimStart().StartsWith(";", StringComparison.Ordinal)));

        Assert.Contains("Delete \"$INSTDIR\\${UNINSTALL_EXE}\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("RMDir /r", commands, StringComparison.OrdinalIgnoreCase);
        var uninstall = script[script.IndexOf("Section \"Uninstall\"", StringComparison.Ordinal)..];
        Assert.Contains("!insertmacro NST_DELETE_FILES", uninstall, StringComparison.Ordinal);
        Assert.Contains("RMDir \"$INSTDIR\"", uninstall, StringComparison.Ordinal);
        Assert.Contains("DeleteRegKey HKLM \"${UNINSTALL_KEY}\"", uninstall, StringComparison.Ordinal);
    }
}
