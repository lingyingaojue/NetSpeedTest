using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// 语言资源守卫：中英两份字典的键集合必须完全一致，否则英文界面会静默显示键名。
/// 托盘与结果气泡这一批新增的键单独再钉一次。
/// </summary>
public class LocalizationKeyTests
{
    private static readonly Regex KeyPattern = new(@"x:Key=""([^""]+)""", RegexOptions.Compiled);

    private static readonly string[] TrayAndNotifyKeys =
    {
        "Tray_Show",
        "Tray_StartDownload",
        "Tray_StartUpload",
        "Tray_StartFull",
        "Tray_Cancel",
        "Tray_Exit",
        "Notify_ResultSummary",
        // TestMode.DisplayNameKey 承诺的映射键，缺一个界面上就会显示成键名。
        "Mode_Download",
        "Mode_Upload",
        "Mode_Full"
    };

    [Fact]
    public void Chinese_and_english_resources_have_identical_keys()
    {
        var zh = KeysOf("Strings.zh-CN.xaml");
        var en = KeysOf("Strings.en-US.xaml");

        Assert.NotEmpty(zh);
        Assert.True(zh.SetEquals(en),
            "中英语言资源键不一致：仅中文 [" + string.Join(", ", Missing(zh, en)) +
            "]，仅英文 [" + string.Join(", ", Missing(en, zh)) + "]");
    }

    [Fact]
    public void Tray_and_notification_keys_exist_in_both_languages()
    {
        var zh = KeysOf("Strings.zh-CN.xaml");
        var en = KeysOf("Strings.en-US.xaml");

        foreach (var key in TrayAndNotifyKeys)
        {
            Assert.Contains(key, zh);
            Assert.Contains(key, en);
        }

        // 气泡文案是 string.Format 模板，三个占位符缺一个就会显示成未替换的花括号。
        var template = ReadmeAssertions.ReadSourceFile(Path.Combine("Languages", "Strings.zh-CN.xaml"));
        Assert.Contains("Notify_ResultSummary\">下载 {0} | 上传 {1} | 总均速 {2}<", template, StringComparison.Ordinal);
    }

    private static HashSet<string> KeysOf(string fileName)
    {
        var text = ReadmeAssertions.ReadSourceFile(Path.Combine("Languages", fileName));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in KeyPattern.Matches(text)) keys.Add(match.Groups[1].Value);
        return keys;
    }

    private static IEnumerable<string> Missing(HashSet<string> source, HashSet<string> other)
    {
        foreach (var key in source)
            if (!other.Contains(key)) yield return key;
    }
}
