using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Views;
using Xunit;

namespace NetSpeedTest.Tests;

public class DialogsUiTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [Theory]
    [InlineData("AboutWindow", "Close_Click")]
    [InlineData("OpenSourceLicensesPage", "")]
    [InlineData("EulaPage", "Revoke_Click,Close_Click")]
    [InlineData("EulaWindow", "Agree_Click,Disagree_Click,Close_Click")]
    [InlineData("AdWindow", "Close_Click")]
    [InlineData("UpdateWindow", "Download_Click,Later_Click")]
    [InlineData("TestResultWindow", "Copy_Click,Export_Click,Close_Click")]
    public void Long_content_scrolls_independently_of_page_titles_and_actions(string view, string handlers)
    {
        var doc = XDocument.Parse(ReadmeAssertions.ReadSourceFile(Path.Combine("Views", view + ".xaml")));
        var scroll = Assert.Single(doc.Descendants(Wpf + "ScrollViewer"));
        Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", (string?)scroll.Attribute("HorizontalScrollBarVisibility"));
        var title = Assert.Single(doc.Descendants(Wpf + "TextBlock"),
            element => (string?)element.Attribute("Style") == "{StaticResource NstPageTitle}");
        Assert.DoesNotContain(scroll, title.Ancestors());
        foreach (var handler in handlers.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var action = Assert.Single(doc.Descendants(Wpf + "Button"),
                element => (string?)element.Attribute("Click") == handler);
            Assert.DoesNotContain(scroll, action.Ancestors());
        }
    }
}

// 复用唯一的 STA 测试宿主；不显示窗口、不访问注册表、不执行复制或导出。
public partial class ThemeIntegrationTests
{
    [Theory]
    [InlineData(TestMode.Download, ThemeMode.Light, "zh-CN", "测速完成")]
    [InlineData(TestMode.Upload, ThemeMode.Dark, "en-US", "Test Complete")]
    [InlineData(TestMode.Full, ThemeMode.Light, "en-US", "Test Complete")]
    [InlineData(TestMode.Full, ThemeMode.Dark, "zh-CN", "测速完成")]
    public void Result_window_keeps_actions_on_screen_even_with_long_adapter_errors(
        TestMode mode, ThemeMode theme, string language, string expectedTitle)
    {
        WithDialogResources(theme, language, () =>
        {
            var adapters = mode == TestMode.Full ? new[]
            {
                new SpeedTestResult { NetworkAdapterName = "Ethernet", DownloadMbps = 100_000, UploadMbps = 995.4 },
                new SpeedTestResult { NetworkAdapterName = new string('W', 120), ErrorMessage = new string('E', 512) }
            } : null;
            var dialog = new TestResultWindow(mode, 123, 100_000, 995.4, 1024, 100_995.4,
                4.5, 32, 6, 0.3, nicResults: adapters);
            try
            {
                Assert.Equal(expectedTitle, dialog.Title);
                Assert.Equal(mode != TestMode.Upload, dialog.DownloadRow.Visibility == Visibility.Visible);
                Assert.Equal(mode != TestMode.Download, dialog.UploadRow.Visibility == Visibility.Visible);
                Assert.Equal(mode == TestMode.Full, dialog.TotalAvgRow.Visibility == Visibility.Visible);
                Assert.Equal(adapters != null, dialog.NicResultsPanel.Visibility == Visibility.Visible);
                Assert.Equal("100.00 Gbps", dialog.DlValue.Text);

                // 验证真实的复制格式，不读写系统剪贴板。
                var summary = dialog.BuildClipboardText();
                Assert.StartsWith(language == "en-US" ? "NetSpeedTest results" : "NetSpeedTest 测速结果", summary);
                Assert.Equal(mode != TestMode.Upload, summary.Contains(LocalizationService.Get("Res_Download")));
                Assert.Equal(mode != TestMode.Download, summary.Contains(LocalizationService.Get("Res_Upload")));
                Assert.Equal(mode == TestMode.Full, summary.Contains(LocalizationService.Get("Res_TotalAvg")));
                foreach (var field in new[] { "Res_Duration", "Res_TotalTraffic", "Res_Lan", "Res_Jitter", "Res_Wan", "Res_PacketLoss" })
                    Assert.Contains(LocalizationService.Get(field) + ": ", summary);

                var root = Assert.IsType<Grid>(dialog.Content);
                dialog.Content = null;
                var host = new Border { Width = 680, Height = 372, Child = root };
                host.Measure(new Size(host.Width, host.Height));
                host.Arrange(new Rect(0, 0, host.Width, host.Height));
                host.UpdateLayout();

                var footer = dialog.ResultActions;
                var top = footer.TranslatePoint(new Point(0, 0), host).Y;
                var body = dialog.ResultScroll;
                Assert.True(footer.ActualHeight > 0 && top + footer.ActualHeight <= host.Height);
                Assert.True(body.ActualHeight > 0 && body.TranslatePoint(new Point(0, body.ActualHeight), host).Y <= top);
                if (adapters != null)
                {
                    Assert.Equal(2, dialog.NicResultsList.Items.Count);
                    Assert.True(body.ScrollableHeight > 0);
                }
            }
            finally { dialog.Close(); }
        });
    }

    [Theory]
    [InlineData(TestMode.Download)]
    [InlineData(TestMode.Upload)]
    [InlineData(TestMode.Full)]
    public void Per_adapter_metrics_follow_the_test_direction_and_errors_do_not_report_fake_rates(TestMode mode)
    {
        WithDialogResources(ThemeMode.Dark, "en-US", () =>
        {
            var dialog = new TestResultWindow(mode, 10, 120, 30, 1024, 150, 4, 32, 6, null,
                nicResults: [new SpeedTestResult { NetworkAdapterName = "Ethernet", DownloadMbps = 120, UploadMbps = 30,
                                                  TotalBytes = 1536, PacketLoss = 0 },
                             new SpeedTestResult { NetworkAdapterName = "Wi-Fi", ErrorMessage = "Disconnected" }]);
            try
            {
                var root = Assert.IsType<Grid>(dialog.Content);
                dialog.Content = null;
                root.Measure(new Size(700, 520));
                root.Arrange(new Rect(0, 0, 700, 520));
                root.UpdateLayout();
                var labels = FindVisualChildren<TextBlock>(dialog.NicResultsList)
                    .Where(t => IsEffectivelyVisible(t, root)).Select(t => t.Text).ToArray();
                Assert.Contains("Disconnected", labels);
                Assert.Equal(mode == TestMode.Upload ? 0 : 1, labels.Count(t => t == LocalizationService.Get("Metric_Download")));
                Assert.Equal(mode == TestMode.Download ? 0 : 1, labels.Count(t => t == LocalizationService.Get("Metric_Upload")));
                Assert.Single(labels, t => t == LocalizationService.Get("Metric_Lan"));
                Assert.Single(labels, t => t == LocalizationService.Get("Metric_Traffic"));
                Assert.Single(labels, t => t == LocalizationService.Get("Recent_PacketLoss"));
                Assert.Contains("1.5 KB", labels);
                Assert.Contains("0.0%", labels);
                Assert.Equal("--", dialog.PacketLossValue.Text);
                Assert.Contains(LocalizationService.Get("Res_PacketLoss") + ": --", dialog.BuildClipboardText());
            }
            finally { dialog.Close(); }
        });
    }

    [Theory]
    [InlineData(null, false, "Failed")]
    [InlineData(0d, false, "Partial")]
    [InlineData(12d, true, "Cancelled")]
    public void Non_success_results_identify_the_outcome_and_preserve_unmeasured_values(double? download, bool cancelled, string title)
    {
        WithDialogResources(ThemeMode.Light, "en-US", () =>
        {
            var dialog = new TestResultWindow(TestMode.Full, 1, download, null, 0, download,
                null, null, 0, null, notice: "Test stopped", cancelled: cancelled);
            try
            {
                Assert.Equal(title, dialog.Title);
                Assert.Equal(Visibility.Collapsed, dialog.SuccessIcon.Visibility);
                Assert.Contains("Test stopped", dialog.BuildClipboardText());
                Assert.Equal("--", dialog.LanValue.Text);
                Assert.Equal("0 ms", dialog.JitterValue.Text);
                Assert.Equal("--", dialog.UlValue.Text);
                Assert.Equal(download.HasValue, dialog.TotalAvgValue.Text != "--");
            }
            finally { dialog.Close(); }
        });
    }

    [Theory]
    [InlineData("zh-CN", ThemeMode.Dark, "此版本未提供更新说明。")]
    [InlineData("en-US", ThemeMode.Light, "No release notes are available for this version.")]
    public void About_and_update_text_resolves_in_the_active_language_with_and_without_notes(
        string language, ThemeMode theme, string fallback)
    {
        // 直接读取指定语言的源资源，不借用被测的运行时语言回退，也不绑定上个版本的措辞。
        var resources = XDocument.Load(ReadmeAssertions.SourceFile($"Languages/Dialogs/{language}.xaml"));
        XName key = "{http://schemas.microsoft.com/winfx/2006/xaml}Key";
        var expected = resources.Root!.Elements()
            .Where(e => ((string?)e.Attribute(key))?.StartsWith("Dlg_Release", StringComparison.Ordinal) == true)
            .Select(e => e.Value).Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(expected);

        WithDialogResources(theme, language, () =>
        {
            var about = new AboutPage();
            var latest = Assert.Single(about.Changelog);
            Assert.Equal("V" + about.VersionBadge, latest.Version);
            Assert.Equal(expected, latest.Details.Order(StringComparer.Ordinal));
            Assert.DoesNotContain(latest.Details, entry => entry.StartsWith("Dlg_"));
            foreach (var body in new[] { "  ", "News\nDetails" })
            {
                var dialog = new UpdateWindow("2.0", body, "https://example.org/");
                try
                {
                    Assert.Contains("2.0", dialog.TitleText.Text);
                    Assert.Equal(string.IsNullOrWhiteSpace(body) ? fallback : body, dialog.BodyText.Text);
                }
                finally { dialog.Close(); }
            }
        });
    }

    [Theory]
    [InlineData(true, "zh-CN", "不同意")]
    [InlineData(false, "en-US", "Revoke consent and exit")]
    public void Agreement_remains_opt_in_with_distinct_first_launch_and_review_actions(
        bool firstLaunch, string language, string negativeAction)
    {
        WithDialogResources(ThemeMode.Light, language, () =>
        {
            var dialog = new EulaWindow(firstLaunch);
            try
            {
                Assert.False(dialog.Agreed);
                Assert.False(dialog.Revoked);
                Assert.Equal(EulaText.Text, dialog.EulaText);
                Assert.Equal(negativeAction, dialog.DisagreeBtn.Content);
                Assert.Equal(firstLaunch, dialog.AgreeBtn.Visibility == Visibility.Visible);
                Assert.Equal(!firstLaunch, dialog.CloseBtn.Visibility == Visibility.Visible);
            }
            finally { dialog.Close(); }
        });
    }

    private void WithDialogResources(ThemeMode theme, string language, Action check)
    {
        _wpf.Run(() =>
        {
            var dictionaries = _wpf.Application.Resources.MergedDictionaries;
            var dictionary = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/NetSpeedTest;component/Languages/Strings.{language}.xaml")
            };
            ThemeService.Apply(theme);
            dictionaries.Insert(0, dictionary);
            try { check(); }
            finally
            {
                dictionaries.Remove(dictionary);
                ThemeService.Apply(ThemeMode.Dark);
            }
        });
    }
}
