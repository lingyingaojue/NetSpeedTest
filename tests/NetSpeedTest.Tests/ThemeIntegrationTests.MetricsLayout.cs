using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.WPF;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.ViewModels;
using NetSpeedTest.Views;
using SkiaSharp;
using Xunit;

namespace NetSpeedTest.Tests;

// 真实的 MainWindow XAML/绑定/转换器/主题资源布局回归，复用 ThemeIntegrationTests 的唯一 WPF STA fixture。
// 隔离方式：不调用 MainWindow.Show / 不创建 HWND；构造真实 MainWindow 后把其生产根 Grid 脱离 Window，
// 放入内存 Border 按目标窗口客户区大小 Measure/Arrange。SourceInitialized 不触发，因此不注册托盘图标；
// DataContext 是内存桩，不构造生产 App 或服务，不读写 %LOCALAPPDATA%、不联网、不启动测速。
public partial class ThemeIntegrationTests
{
    private static readonly (string Name, double Width, double Height)[] MetricsSizes =
    {
        ("1280x720", 1280, 720),
        ("1000x563", 1000, 563),
    };

    private static readonly (string Name, ThemeMode Theme)[] MetricsThemes =
    {
        ("dark", ThemeMode.Dark),
        ("light", ThemeMode.Light),
    };

    private static readonly string[] MetricsLanguages = { "zh-CN", "en-US" };
    private static readonly string[] MetricsProfiles = { "normal", "threshold", "gbps", "long" };
    private static readonly string[] MetricsModes = { "full", "download", "upload" };

    private static readonly string[] MetricNames =
    {
        "MetricDownload", "MetricUpload", "MetricTotal", "MetricDuration", "MetricLan", "MetricJitter", "MetricWan", "MetricPacketLoss", "MetricTraffic"
    };

    private static readonly string[] LowerMetricNames =
    {
        "MetricDuration", "MetricLan", "MetricJitter", "MetricWan", "MetricPacketLoss", "MetricTraffic"
    };

    private static readonly IReadOnlyDictionary<string, string> ZhMetricLabels = new Dictionary<string, string>
    {
        ["MetricDownload"] = "下载速率",
        ["MetricUpload"] = "上传速率",
        ["MetricTotal"] = "总速度",
        ["MetricDuration"] = "测速时长",
        ["MetricLan"] = "内网延迟",
        ["MetricJitter"] = "抖动延迟",
        ["MetricWan"] = "外网延迟",
        ["MetricPacketLoss"] = "丢包率",
        ["MetricTraffic"] = "总流量",
    };

    private static readonly IReadOnlyDictionary<string, string> EnMetricLabels = new Dictionary<string, string>
    {
        ["MetricDownload"] = "Download",
        ["MetricUpload"] = "Upload",
        ["MetricTotal"] = "Total",
        ["MetricDuration"] = "Duration",
        ["MetricLan"] = "LAN Latency",
        ["MetricJitter"] = "Jitter",
        ["MetricWan"] = "WAN Latency",
        ["MetricPacketLoss"] = "Packet Loss",
        ["MetricTraffic"] = "Total Traffic",
    };

    private static readonly MetricsPreviewProfile[] MetricsPreviewProfiles =
    {
        // 普通 Mbps 值：与 QA F2 的合成桩一致（下载 286.40 / 上传 42.70 / 总计 329.10）。
        new("normal", 286.40, 42.70, 12.3, 23.0, 31.5, 2, "0.0%", 0, 0.0, 403_701_760, "20", "20"),
        // 999.95 恰好转入 Gbps（1.00 Gbps）；999.94 仍为 Mbps，用于锁住阈值两侧。
        new("threshold", 999.95, 999.94, 12.3, 23.0, 31.5, 2, "0.0%", 0, 0.0, 18_874_368, "21", "21"),
        // 三位整数 100.00 Gbps、四位整数 1000.00 Gbps，以及四位整数总速率 1100.00 Gbps。
        new("gbps", 100_000.0, 1_000_000.0, 12.3, 23.0, 31.5, 2, "0.0%", 0, 0.0, 18_874_368, "30", "30"),
        // 有限的长值上限：约 100 小时显示为长 min s、大流量显示为四位整数 TB、丢包收发计数仍为普通六位计数、
        // 延迟/抖动为七位毫秒整数。它们都是转换器正常有限输入，用于触发次要项（时长）换行，不使用 NaN/Infinity/MaxValue 或超长收包计数。
        new("long", 286.40, 42.70, 359_999.9, 1_234_567.0, 9_876_543.0, 7_654_321, "12.3%", 1, 12.3, 9_876_543_210_987_654, "123456", "123457"),
    };

    public static IEnumerable<object[]> MetricsLayoutCases()
    {
        foreach (var (sizeName, width, height) in MetricsSizes)
            foreach (var (themeName, _) in MetricsThemes)
                foreach (var language in MetricsLanguages)
                    foreach (var profile in MetricsProfiles)
                        foreach (var mode in MetricsModes)
                            yield return new object[] { sizeName, width, height, themeName, language, profile, mode };
    }

    [Theory]
    [MemberData(nameof(MetricsLayoutCases))]
    public void Live_metrics_use_real_WPF_layout_without_overlap_clipping_or_intrusion(
        string sizeName, double width, double height, string themeName, string languageName, string profileName, string modeName)
    {
        var theme = MetricsThemes.Single(pair => pair.Name == themeName).Theme;
        var profile = MetricsPreviewProfiles.Single(candidate => candidate.Name == profileName);
        var caseName = $"{sizeName}/{themeName}/{languageName}/{profileName}/{modeName}";

        _wpf.Run(() =>
        {
            using var host = new MetricsPreviewHost(_wpf.Application, width, height, theme, languageName, profile, modeName);
            var root = host.Root;
            var rootRect = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            Assert.True(Math.Abs(root.ActualWidth - width) < 0.05, $"{caseName}: 客户区宽度应为 {width}，实际 {root.ActualWidth:F3}");
            Assert.True(Math.Abs(root.ActualHeight - height) < 0.05, $"{caseName}: 客户区高度应为 {height}，实际 {root.ActualHeight:F3}");

            var metrics = host.Find<StackPanel>("MetricsPanel");
            var primary = host.Find<WrapPanel>("PrimaryMetricsPanel");
            var secondary = host.Find<Grid>("SecondaryMetricsPanel");
            var metricsRect = BoundsInRoot(metrics, root);
            var primaryRect = BoundsInRoot(primary, root);
            var secondaryRect = BoundsInRoot(secondary, root);
            Assert.True(Contains(rootRect, metricsRect), $"{caseName}: 指标容器 {Fmt(metricsRect)} 应在客户区 {Fmt(rootRect)} 内");
            Assert.True(Contains(metricsRect, primaryRect), $"{caseName}: 上层指标组 {Fmt(primaryRect)} 应在指标容器 {Fmt(metricsRect)} 内");
            Assert.True(Contains(metricsRect, secondaryRect), $"{caseName}: 下层指标组 {Fmt(secondaryRect)} 应在指标容器 {Fmt(metricsRect)} 内");
            Assert.True(primaryRect.Bottom <= secondaryRect.Top + 0.05, $"{caseName}: 上层应在下层之上且不重叠");

            var expectedVisible = ExpectedVisibleMetricNames(modeName);
            var actualVisible = MetricNames.Where(name => IsEffectivelyVisible(host.Find<FrameworkElement>(name), root)).ToArray();
            Assert.Equal(expectedVisible, actualVisible);
            Assert.Equal(modeName == "full" ? 9 : 7, actualVisible.Length);
            Assert.Equal(modeName == "full" ? 3 : 1, primary.Children.OfType<FrameworkElement>().Count(child => IsEffectivelyVisible(child, root)));
            Assert.Equal(6, secondary.Children.OfType<StackPanel>().Count(child => IsEffectivelyVisible(child, root)));
            foreach (var hiddenName in MetricNames.Except(actualVisible))
            {
                var hidden = host.Find<FrameworkElement>(hiddenName);
                Assert.Equal(Visibility.Collapsed, hidden.Visibility);
                Assert.True(hidden.ActualWidth <= 0.01 && hidden.ActualHeight <= 0.01, $"{caseName}: 不可见项 {hiddenName} 不应占布局空间，实际 {hidden.ActualWidth:F2}x{hidden.ActualHeight:F2}");
            }

            var palette = ExpectedPalette(root);
            var geometry = new List<(string Owner, Rect Layout, Rect Ink)>();
            var itemRects = new Dictionary<string, Rect>();
            foreach (var name in actualVisible)
            {
                var item = host.Find<StackPanel>(name);
                var rect = BoundsInRoot(item, root);
                itemRects[name] = rect;
                Assert.True(item.Visibility == Visibility.Visible, $"{caseName}: {name} 应为 Visible");
                Assert.True(item.ActualWidth > 0 && item.ActualHeight > 0, $"{caseName}: {name} 应有正的实际尺寸");
                Assert.True(Contains(rootRect, rect), $"{caseName}: {name} 在客户区外：{Fmt(rect)}");
                Assert.True(Contains(metricsRect, rect), $"{caseName}: {name} 在指标容器外：{Fmt(rect)}");
                var ownPanel = name is "MetricDownload" or "MetricUpload" or "MetricTotal" ? primaryRect : secondaryRect;
                Assert.True(Contains(ownPanel, rect), $"{caseName}: {name} 在自己的层容器外：{Fmt(rect)} / {Fmt(ownPanel)}");

                // 上层整体按内容取宽；下层每项在自己的等宽星号列内。
                var isRate = name is "MetricDownload" or "MetricUpload" or "MetricTotal";
                if (isRate)
                {
                    var contentDesiredWidth = item.DesiredSize.Width - item.Margin.Left - item.Margin.Right;
                    Assert.True(Math.Abs(item.ActualWidth - contentDesiredWidth) < 0.05,
                        $"{caseName}: 上层 {name} 应按内容取宽，ActualWidth={item.ActualWidth:F2}, DesiredContentWidth={contentDesiredWidth:F2}");
                }
                else
                {
                    var column = (int)item.GetValue(Grid.ColumnProperty);
                    var columnWidth = secondary.ColumnDefinitions[column].ActualWidth;
                    Assert.True(Math.Abs(columnWidth - secondary.ActualWidth / 6) < 0.05, $"{caseName}: 第 {column} 列应与其他列等宽，实际 {columnWidth:F2}");
                    var columnLeft = secondaryRect.Left + secondary.ColumnDefinitions.Take(column).Sum(definition => definition.ActualWidth);
                    var columnRect = new Rect(columnLeft, secondaryRect.Top, columnWidth, secondaryRect.Height);
                    Assert.True(Contains(columnRect, rect), $"{caseName}: {name} 应位于自己的第 {column} 列 {Fmt(columnRect)} 内，实际 {Fmt(rect)}");
                    Assert.True(Math.Abs(item.ActualWidth + item.Margin.Left + item.Margin.Right - columnWidth) < 0.05,
                        $"{caseName}: {name} 应占满本列扣除边距后的宽度");
                }

                var expectedTexts = ExpectedMetricTexts(profileName, languageName, modeName, name);
                var texts = FindVisualChildren<TextBlock>(item).ToList();
                Assert.Equal(expectedTexts.Length, texts.Count);
                if (isRate)
                {
                    var number = BoundsInRoot(texts[1], root);
                    var unit = BoundsInRoot(texts[2], root);
                    Assert.True(number.Right < unit.Left && number.Top < unit.Top && number.Bottom >= unit.Bottom,
                        $"{caseName}: {name} 单位应位于读数右侧、同一行内");
                    Assert.True(texts[1].FontSize >= texts[2].FontSize * 2);
                }
                for (var index = 0; index < texts.Count; index++)
                {
                    var tb = texts[index];
                    var role = index == 0 ? "label" : index == 1 ? "value" : isRate ? "unit" : "detail";
                    var actualText = ActualText(tb);
                    Assert.Equal(expectedTexts[index], actualText);
                    Assert.True(IsEffectivelyVisible(tb, root), $"{caseName}: {name}/{role} 应实际可见");
                    Assert.True(tb.ActualWidth > 0 && tb.ActualHeight > 0, $"{caseName}: {name}/{role} 应有正的实际文字尺寸");
                    var textRect = BoundsInRoot(tb, root);
                    Assert.True(Contains(rect, textRect), $"{caseName}: {name}/{role} 文字 {Fmt(textRect)} 超出本项容器 {Fmt(rect)}（'{actualText}'）");
                    Assert.Equal(TextWrapping.Wrap, tb.TextWrapping);
                    Assert.Equal(TextTrimming.None, tb.TextTrimming);
                    if (role == "value")
                    {
                        Assert.True(tb.FontSize > texts[0].FontSize && tb.FontWeight.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight(),
                            $"{caseName}: {name} 数值应比标签醒目");
                        if (isRate)
                            Assert.True(tb.FontSize > host.Find<StackPanel>("MetricDuration").Children.OfType<TextBlock>().ElementAt(1).FontSize,
                                $"{caseName}: 主速率应明显大于辅助指标");
                    }
                    var expectedForeground = role == "label" || role == "detail" ? palette.Muted : name switch
                    {
                        "MetricDownload" => palette.Download,
                        "MetricUpload" => palette.Upload,
                        "MetricPacketLoss" => profile.PacketLossLevel == 2 ? palette.Error : profile.PacketLossLevel == 1 ? palette.Warning : palette.Success,
                        _ => palette.Primary, // 中性读数不暗示网络质量，只有丢包按级别提示。
                    };
                    Assert.Equal(expectedForeground, ColorOf(tb.Foreground));

                    // 真实 WPF 布局完整性：用同一字体/字号/加粗计算整段文字在 ActualWidth 下需要的行高，实际分配高度必须足够。
                    // FormattedText 使用比例数字，不能测量界面的等宽数字；用相同排版选项的
                    // 独立 TextBlock 先测无约束自然宽度，再测给定宽度下完整内容需要的高度。
                    var probe = new TextBlock
                    {
                        Text = actualText, FontFamily = tb.FontFamily, FontSize = tb.FontSize,
                        FontStyle = tb.FontStyle, FontWeight = tb.FontWeight, FontStretch = tb.FontStretch,
                        TextWrapping = TextWrapping.Wrap, Language = tb.Language
                    };
                    Typography.SetNumeralAlignment(probe, Typography.GetNumeralAlignment(tb));
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    var naturalWidth = probe.DesiredSize.Width;
                    var singleLineHeight = probe.DesiredSize.Height;
                    probe.Measure(new Size(tb.ActualWidth + 0.05, double.PositiveInfinity));
                    var requiredWrappedHeight = probe.DesiredSize.Height;
                    Assert.True(tb.ActualHeight + 0.75 >= requiredWrappedHeight,
                        $"{caseName}: {name}/{role} 文字高度不足，可能被裁切：actual={tb.ActualHeight:F2}, required={requiredWrappedHeight:F2}, '{actualText}'");
                    var requiredLineCount = Math.Max(1, (int)Math.Round(requiredWrappedHeight / singleLineHeight));
                    var actualLineCount = ActualLineCount(tb);
                    // 实际行数不得少于完整文本所需的最少行数。
                    Assert.True(actualLineCount >= requiredLineCount,
                        $"{caseName}: {name}/{role} 实际仅排版 {actualLineCount} 行，但完整文本至少需要 {requiredLineCount} 行（不得裁切/省略）：'{actualText}'");
                    if (naturalWidth > tb.ActualWidth + 0.05)
                    {
                        Assert.True(requiredLineCount >= 2, $"{caseName}: {name}/{role} 自然宽 {naturalWidth:F2} 超过可用 {tb.ActualWidth:F2}，应换行（'{actualText}'）");
                        Assert.True(tb.ActualHeight > singleLineHeight * 1.5,
                            $"{caseName}: {name}/{role} 自然宽 {naturalWidth:F2} 超过可用 {tb.ActualWidth:F2}，应在本项内换行（'{actualText}'）");
                    }

                    Rect ink = InkBoundsInRoot(tb, root);
                    geometry.Add(($"{name}/{role}", textRect, ink));
                }
            }

            // 九项（或单模式七项）容器两两不相交；所有实际文字布局矩形、字形墨迹边界也两两不相交。
            AssertNoPairwiseOverlap(itemRects.Select(pair => (pair.Key, pair.Value, pair.Value)).ToList(), $"{caseName}: 指标项");
            var nonEmptyInk = geometry.Where(entry => !entry.Ink.IsEmpty && entry.Ink.Width > 0 && entry.Ink.Height > 0).ToList();
            Assert.True(nonEmptyInk.Count >= geometry.Count - 0, $"{caseName}: 应能取得真实字形边界，实际仅 {nonEmptyInk.Count}/{geometry.Count} 个非空");
            AssertNoPairwiseOverlap(geometry, $"{caseName}: 实际文字/字形");
            foreach (var entry in geometry)
            {
                Assert.True(Contains(rootRect, entry.Layout), $"{caseName}: 文字布局矩形 {entry.Owner} 超出客户区");
                Assert.True(Contains(Inflate(rootRect, 1.0), entry.Ink), $"{caseName}: 字形墨迹 {entry.Owner} 超出客户区：{Fmt(entry.Ink)}");
            }

            // 三项加上间距后确实放不下时，允许整项折行；不允许为换行而截断数值。
            var upper = primary.Children.OfType<StackPanel>().Where(child => IsEffectivelyVisible(child, root)).ToList();
            var upperRects = upper.Select(item => itemRects[(string)item.Name]).ToList();
            var metricsCenter = metricsRect.Left + metricsRect.Width / 2;
            var primaryCenter = primaryRect.Left + primaryRect.Width / 2;
            Assert.True(Math.Abs(primaryCenter - metricsCenter) <= 0.51,
                $"{caseName}: 上层整体应居中，primaryCenter={primaryCenter:F2}, metricsCenter={metricsCenter:F2}");
            if (upper.Count == 3)
            {
                if (upper.Sum(item => item.DesiredSize.Width) <= primaryRect.Width + 0.05)
                    Assert.True(upperRects.Max(rect => rect.Top) - upperRects.Min(rect => rect.Top) <= 0.05,
                        $"{caseName}: 宽度足够时三项速率应同一行完整显示");
                for (var index = 1; index < upperRects.Count; index++)
                {
                    var previous = upperRects[index - 1];
                    var next = upperRects[index];
                    Assert.True(next.Top >= previous.Bottom - 0.05 || next.Left > previous.Right, $"{caseName}: 上层速率顺序应为下载、上传、总速率，从左到右且不相交");
                }
            }
            else
            {
                Assert.Single(upper);
                Assert.True(Math.Abs(upperRects[0].Left + upperRects[0].Width / 2 - metricsCenter) <= 0.51,
                    $"{caseName}: 单下载/单上传时唯一保留的速率项应居中，项中心={(upperRects[0].Left + upperRects[0].Right) / 2:F2}, metricsCenter={metricsCenter:F2}");
            }

            // 双向允许拖动分割线；单向隐藏另一张卡与分割线，唯一可见曲线使用完整图表区。
            var chartGrid = host.Find<Grid>("ChartGrid");
            var chartRect = BoundsInRoot(chartGrid, root);
            Assert.True(Contains(rootRect, chartRect), $"{caseName}: ChartGrid 应在客户区内");
            Assert.True(chartGrid.ActualHeight >= 150.0, $"{caseName}: ChartGrid 高度应 ≥150 DIP，实际 {chartGrid.ActualHeight:F2}");
            var chartCards = chartGrid.Children.OfType<Border>().ToList();
            Assert.Equal(2, chartCards.Count);
            var splitter = Assert.Single(chartGrid.Children.OfType<GridSplitter>());
            Assert.Equal(modeName == "full" ? Visibility.Visible : Visibility.Collapsed, splitter.Visibility);
            if (modeName == "full")
            {
                AssertHittable(splitter, root);
                Assert.True(Math.Abs(splitter.ActualHeight - chartGrid.ActualHeight) < 0.05, $"{caseName}: 可拖动区域应贯穿图表");
            }
            else
            {
                Assert.Equal(0, splitter.ActualWidth);
                Assert.Equal(0, splitter.ActualHeight);
            }
            for (var index = 0; index < chartCards.Count; index++)
            {
                var card = chartCards[index];
                var chart = Assert.Single(FindVisualChildren<CartesianChart>(card));
                var visible = index == 0 ? modeName != "upload" : modeName != "download";
                Assert.Equal(visible, IsEffectivelyVisible(chart, root));
                Assert.Equal(visible ? Visibility.Visible : Visibility.Collapsed, card.Visibility);
                if (!visible)
                {
                    Assert.Equal(0, card.ActualWidth);
                    Assert.Equal(0, card.ActualHeight);
                    continue;
                }
                if (modeName != "full")
                    Assert.True(Math.Abs(card.ActualWidth - chartGrid.ActualWidth) < 0.05, $"{caseName}: 单向测速不应留出另一张图的空白列");
                Assert.True(card.ActualHeight > 0 && Math.Abs(card.ActualHeight - chartGrid.ActualHeight) < 0.05, $"{caseName}: 图表卡 {index} 高度应等于 ChartGrid，实际 {card.ActualHeight:F2}");
                Assert.True(chart.ActualHeight >= 100.0, $"{caseName}: 图表控件 {index} 实际高度应 ≥100 DIP，实际 {chart.ActualHeight:F2}");
                Assert.True(chart.ActualWidth > 0, $"{caseName}: 图表控件 {index} 应有正宽度");
                Assert.True(Contains(rootRect, BoundsInRoot(chart, root)), $"{caseName}: 图表控件 {index} 应在客户区内");
            }

            // 不假设操作行具体层数，检查真实可见性、命中对象、切卡和取消命令。
            var cancel = host.Find<Button>("CancelButton");
            Assert.Same(host.Stub.CancelTestCommand, cancel.Command);
            AssertHittable(cancel, root);
            Assert.False(IsEffectivelyVisible(host.Find<Grid>("HomePanel"), root));
            var chartPicker = Assert.Single(FindVisualChildren<ComboBox>(root), c => ReferenceEquals(c.ItemsSource, host.Stub.ChartAdapterOptions));
            AssertHittable(chartPicker, root);
            Assert.Equal(host.Stub.SelectedChartAdapter, chartPicker.SelectedItem);
            Assert.All(NavigationButtons(host), button => Assert.False(button.IsEnabled));
            var prefix = languageName == "zh-CN" ? "活跃线程" : "Active Threads";
            var badgeLabel = Assert.Single(FindVisualChildren<TextBlock>(root), label =>
                IsEffectivelyVisible(label, root) && ActualText(label).Contains(prefix, StringComparison.OrdinalIgnoreCase));
            Assert.Contains("8", ActualText(badgeLabel));
            Assert.True(Contains(rootRect, BoundsInRoot(badgeLabel, root)), $"{caseName}: 线程徽标文字应在客户区内");
            if (profileName == "normal" && modeName == "full")
                SavePreview(host, "running", sizeName, themeName, languageName);
        });
    }

    [Theory]
    [InlineData("download", "286.40 Mbps")]
    [InlineData("upload", "42.70 Mbps")]
    [InlineData("full", "286.40 Mbps", "42.70 Mbps")]
    public void Live_adapter_rates_and_arrows_only_show_measured_directions(string mode, params string[] expected)
    {
        _wpf.Run(() =>
        {
            using var host = new MetricsPreviewHost(_wpf.Application, 1000, 563, ThemeMode.Dark, "zh-CN",
                MetricsPreviewProfiles.Single(p => p.Name == "normal"), mode);
            var strip = host.Find<ScrollViewer>("AdapterScrollViewer");
            var rates = FindVisualChildren<TextBlock>(strip)
                .Where(t => IsEffectivelyVisible(t, host.Root) && t.Text.EndsWith(" Mbps", StringComparison.Ordinal));
            Assert.Equal(expected, rates.Select(t => t.Text));
            var arrows = FindVisualChildren<Wpf.Ui.Controls.SymbolIcon>(strip)
                .Where(i => IsEffectivelyVisible(i, host.Root)).Select(i => i.Symbol.ToString());
            string[] expectedArrows = mode switch
            {
                "download" => ["ArrowDown20"],
                "upload" => ["ArrowUp20"],
                _ => ["ArrowDown20", "ArrowUp20"]
            };
            Assert.Equal(expectedArrows, arrows);
            var details = host.Find<Expander>("AdapterDetails");
            details.IsExpanded = true;
            host.Layout();
            Assert.False(IsEffectivelyVisible(strip, host.Root));
            Assert.True(IsEffectivelyVisible(host.Find<ScrollViewer>("DetailsScrollViewer"), host.Root));
            AssertHittable(host.Find<Button>("CancelButton"), host.Root);
        });
    }

    [Fact]
    public void Overflowing_primary_rates_wrap_as_whole_content_sized_items_with_the_block_still_centered()
    {
        // 辅助压力：真实窗口最小支持宽度是 1000；这里把同一份生产根布局放进更窄的 720 DIP 内存宿主，
        // 仅用于验证 WrapPanel 在“整项放不下”时的换行行为，不声称是受支持的窗口尺寸。
        const double forcedWidth = 720, height = 720;
        _wpf.Run(() =>
        {
            var profile = MetricsPreviewProfiles.Single(candidate => candidate.Name == "normal");
            using var host = new MetricsPreviewHost(_wpf.Application, forcedWidth, height, ThemeMode.Dark, "zh-CN", profile, "full");
            var root = host.Root;
            var metrics = host.Find<StackPanel>("MetricsPanel");
            var primary = host.Find<WrapPanel>("PrimaryMetricsPanel");
            var metricsRect = BoundsInRoot(metrics, root);
            var primaryRect = BoundsInRoot(primary, root);
            Assert.True(Contains(metricsRect, primaryRect), "换行后的上层指标组仍应在指标容器内");
            Assert.True(Math.Abs(primaryRect.Left + primaryRect.Width / 2 - (metricsRect.Left + metricsRect.Width / 2)) <= 0.51,
                "上层指标组整体应保持水平居中");

            var items = primary.Children.OfType<StackPanel>().Where(item => IsEffectivelyVisible(item, root)).ToList();
            Assert.Equal(new[] { "MetricDownload", "MetricUpload", "MetricTotal" }, items.Select(item => item.Name).ToArray());
            var rects = items.Select(item => BoundsInRoot(item, root)).ToList();
            var rowTops = rects.Select(rect => Math.Round(rect.Top, 1)).Distinct().ToList();
            Assert.True(rowTops.Count >= 2, $"720 DIP 宿主中三项正常速率应至少换成两行，实际行顶部：{string.Join(", ", rowTops)}");
            for (var index = 0; index < items.Count; index++)
            {
                var item = items[index];
                var rect = rects[index];
                Assert.True(Contains(primaryRect, rect), $"{item.Name} 换行后仍应完整在上层容器内");
                var contentDesiredWidth = item.DesiredSize.Width - item.Margin.Left - item.Margin.Right;
                Assert.True(Math.Abs(item.ActualWidth - contentDesiredWidth) < 0.05,
                    $"{item.Name} 应按整项内容取宽，不因换行被拉伸/截断：Actual={item.ActualWidth:F2}, DesiredContent={contentDesiredWidth:F2}");
                var value = FindVisualChildren<TextBlock>(item).ElementAt(1);
                var singleLine = FormatText(value, ActualText(value));
                Assert.True(value.ActualHeight <= singleLine.Height * 1.05 + 0.05, $"{item.Name} 的完整速率数值应保持单行，实际高度 {value.ActualHeight:F2}");
                Assert.True(Math.Abs(value.ActualWidth - value.DesiredSize.Width) < 0.05, $"{item.Name} 的数值应按自身内容取宽");
            }
            AssertNoPairwiseOverlap(items.Select((item, index) => ((string)item.Name, rects[index], rects[index])).ToList(), "强制窄宿主上层整项");
            // 同一行的项应自左向右且不相交；下一行必须从更靠下的 Top 开始（整项换行）。
            Assert.True(rects[1].Top > rects[0].Bottom || rects[1].Top > rects[0].Top + 0.1 || rects[1].Left > rects[0].Right,
                "前两项应同行相邻或已整项换到下一行，而不是互相覆盖");
            Assert.True(rects.Max(rect => rect.Bottom) > rects.Min(rect => rect.Top) + rects.Min(rect => rect.Height) * 1.5,
                "至少有一个整项应换到下一行");
        });
    }

    private static string[] ExpectedVisibleMetricNames(string mode)
        => MetricNames.Where(name => mode switch
        {
            "download" => name != "MetricUpload" && name != "MetricTotal",
            "upload" => name != "MetricDownload" && name != "MetricTotal",
            _ => true,
        }).ToArray();

    private static string[] ExpectedMetricTexts(string profile, string language, string mode, string name)
    {
        var isEn = language == "en-US";
        var labels = isEn ? EnMetricLabels : ZhMetricLabels;
        var (down, up, total, duration, lan, jitter, wan, loss, traffic) = profile switch
        {
            "normal" => ("286.40 Mbps", "42.70 Mbps", "329.10 Mbps", "12.3 s", "23 ms", "2 ms", "32 ms", "0.0%", "385.0 MB"),
            "threshold" => ("1.00 Gbps", "999.94 Mbps", "2.00 Gbps", "12.3 s", "23 ms", "2 ms", "32 ms", "0.0%", "18.0 MB"),
            "gbps" => ("100.00 Gbps", "1000.00 Gbps", "1100.00 Gbps", "12.3 s", "23 ms", "2 ms", "32 ms", "0.0%", "18.0 MB"),
            "long" => ("286.40 Mbps", "42.70 Mbps", "329.10 Mbps", "5999 min 59 s", "1234567 ms", "7654321 ms", "9876543 ms", "12.3%", "8982.66 TB"),
            _ => throw new ArgumentOutOfRangeException(nameof(profile)),
        };
        var lossProfile = MetricsPreviewProfiles.Single(candidate => candidate.Name == profile);
        var detail = (isEn ? "Recv " : "收 ") + lossProfile.LossReceived + "/" + lossProfile.LossSent;
        return name switch
        {
            "MetricDownload" => [labels[name], .. down.Split(' ')],
            "MetricUpload" => [labels[name], .. up.Split(' ')],
            "MetricTotal" => [labels[name], .. total.Split(' ')],
            "MetricDuration" => new[] { labels[name], duration },
            "MetricLan" => new[] { labels[name], lan },
            "MetricJitter" => new[] { labels[name], jitter },
            "MetricWan" => new[] { labels[name], wan },
            "MetricPacketLoss" => new[] { labels[name], loss, detail },
            "MetricTraffic" => new[] { labels[name], traffic },
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };
    }

    private static (Color Primary, Color Muted, Color Success, Color Warning, Color Error, Color Download, Color Upload) ExpectedPalette(FrameworkElement root)
    {
        Color PaletteColor(string key) => Assert.IsType<SolidColorBrush>(root.FindResource(key)).Color;
        return (PaletteColor("TextPrimaryBrush"), PaletteColor("TextMutedBrush"), PaletteColor("SuccessBrush"),
            PaletteColor("WarningBrush"), PaletteColor("ErrorBrush"), PaletteColor("DownloadChartStroke"), PaletteColor("UploadChartStroke"));
    }

    private static string ActualText(TextBlock tb) => new TextRange(tb.ContentStart, tb.ContentEnd).Text;

    /// <summary>
    /// WPF TextBlock 没有公开的 IsTextTrimmed；这里读取其真实排版结果 LineCount（TextLine.IsTruncated 的上层计数），
    /// 并与 TextTrimming=None、独立测量所需完整行数/高度交叉验证，检测裁切或省略。
    /// </summary>
    private static int ActualLineCount(TextBlock tb)
    {
        var property = typeof(TextBlock).GetProperty("LineCount", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(property);
        return Assert.IsType<int>(property!.GetValue(tb));
    }

    private static FormattedText FormatText(TextBlock tb, string text)
    {
        var typeface = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
        return new FormattedText(text, CultureInfo.GetCultureInfo("en-US"), FlowDirection.LeftToRight, typeface, tb.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(tb).PixelsPerDip);
    }

    private static bool IsEffectivelyVisible(FrameworkElement element, FrameworkElement root)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current) ?? (current as FrameworkElement)?.Parent)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible) return false;
            if (ReferenceEquals(current, root)) return true;
        }
        return false;
    }

    private static Rect BoundsInRoot(FrameworkElement element, FrameworkElement root)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return Rect.Empty;
        GeneralTransform transform = element.TransformToAncestor(root);
        return transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    private static Rect InkBoundsInRoot(TextBlock text, FrameworkElement root)
    {
        Rect ink = VisualTreeHelper.GetDescendantBounds(text);
        if (ink.IsEmpty || ink.Width <= 0 || ink.Height <= 0) return Rect.Empty;
        return text.TransformToAncestor(root).TransformBounds(ink);
    }

    private static bool Contains(Rect outer, Rect inner)
        => !inner.IsEmpty && inner.Left >= outer.Left - 0.05 && inner.Top >= outer.Top - 0.05 && inner.Right <= outer.Right + 0.05 && inner.Bottom <= outer.Bottom + 0.05;

    private static Rect Inflate(Rect rect, double amount) => new(rect.Left - amount, rect.Top - amount, rect.Width + amount * 2, rect.Height + amount * 2);

    private static void AssertNoPairwiseOverlap(List<(string Owner, Rect Layout, Rect Ink)> geometry, string context)
    {
        for (var first = 0; first < geometry.Count; first++)
            for (var second = first + 1; second < geometry.Count; second++)
            {
                foreach (var (kind, selector) in new (string Kind, Func<(string Owner, Rect Layout, Rect Ink), Rect> Select)[]
                         {
                             ("布局矩形", entry => entry.Layout),
                             ("字形墨迹", entry => entry.Ink),
                         })
                {
                    var a = selector(geometry[first]);
                    var b = selector(geometry[second]);
                    if (a.IsEmpty || b.IsEmpty) continue;
                    var overlapWidth = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                    var overlapHeight = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                    Assert.False(overlapWidth > 0.05 && overlapHeight > 0.05,
                        $"{context}: {geometry[first].Owner} 与 {geometry[second].Owner} 的{kind}相交 {overlapWidth:F2}x{overlapHeight:F2}：{Fmt(a)} vs {Fmt(b)}");
                }
            }
    }

    private static string Fmt(Rect rect) => rect.IsEmpty ? "<empty>" : $"({rect.Left:F2},{rect.Top:F2}) {rect.Width:F2}x{rect.Height:F2}";

}

internal sealed record MetricsPreviewProfile(
    string Name, double DownloadMbps, double UploadMbps, double ElapsedSeconds, double LatencyMs, double WanLatencyMs,
    double JitterMs, string PacketLossDisplay, int PacketLossLevel, double PacketLossPercent, long TotalBytes, string LossReceived, string LossSent);

/// <summary>
/// 仅布局用的生产 MainWindow 宿主：真实构造 MainWindow 后立即脱离 Window，不 Show、无 HWND、无托盘注册；
/// 关闭时仅清理由 MainWindow 构造函数注册的本地订阅/临时图标句柄，并按引用移除临时语言字典、恢复 Dark。
/// </summary>
internal sealed class MetricsPreviewHost : IDisposable
{
    private readonly Application _application;
    private readonly ResourceDictionary _languageDictionary;
    private bool _disposed;

    public Window Window { get; }
    public FrameworkElement Root { get; }
    public Border Host { get; }
    public MetricsPreviewStub Stub { get; }

    public MetricsPreviewHost(Application application, double width, double height, ThemeMode theme, string language, MetricsPreviewProfile profile, string mode,
        Action<MetricsPreviewStub>? configure = null)
    {
        _application = application;
        ThemeService.Apply(theme);
        _languageDictionary = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/NetSpeedTest;component/Languages/Strings.{language}.xaml", UriKind.Absolute)
        };
        application.Resources.MergedDictionaries.Insert(0, _languageDictionary);

        Stub = new MetricsPreviewStub(profile, mode, language);
        configure?.Invoke(Stub);
        // MainWindow.xaml 的 Icon="/Resources/app.png" 按 WPF 入口程序集解析。真实产品入口是 NetSpeedTest.exe（资源在 NetSpeedTest 程序集），
        // 这里测试入口是 testhost；仅把 WPF 的资源程序集指向已加载的生产程序集，不触碰产品 XAML/资源。
        Assert.Same(typeof(MainWindow).Assembly, Application.ResourceAssembly);
        Window = new MainWindow { DataContext = Stub };
        Root = Assert.IsAssignableFrom<FrameworkElement>(Window.Content);
        Window.Content = null;
        // Window 是主视图的 XAML 名称作用域；脱离后仍须让 ElementName 绑定找到同一个导航开关。
        NameScope.SetNameScope(Root, NameScope.GetNameScope(Window));
        Root.DataContext = Stub;
        // 内存宿主不播放动画，仍执行生产列宽切换逻辑，抖动也使用真实绑定。
        ((MainWindow)Window).SetChartFocus(mode switch
        {
            "upload" => TestMode.Upload, "download" => TestMode.Download, _ => TestMode.Full
        });

        Host = new Border { Child = Root, Width = width, Height = height, DataContext = Stub, Background = Window.Background };
        // 脱离 Window 后仍要继承窗口的文本颜色和字体，否则未指定 Foreground 的内容在暗色下会变成系统黑色。
        TextElement.SetForeground(Host, Window.Foreground);
        TextElement.SetFontFamily(Host, Window.FontFamily);
        Layout();
    }

    public void Layout()
    {
        Host.Measure(new Size(Host.Width, Host.Height));
        Host.Arrange(new Rect(0, 0, Host.Width, Host.Height));
        Host.UpdateLayout();
        FlushDispatcher();
        Host.UpdateLayout();
    }

    public T Find<T>(string name) where T : FrameworkElement
    {
        var shell = (MainWindow)Window;
        return Assert.IsAssignableFrom<T>(shell.FindName(name) ?? shell.LaunchView.FindName(name) ?? shell.LiveView.FindName(name));
    }

    private static void FlushDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            // MainWindow.OnClosing 正常会 e.Cancel=true 并 Hide() 驻留托盘；测试窗口从未显示，只把私有标志置真以触发正常 Closed 清理。
            var flag = typeof(MainWindow).GetField("_isReallyClosing", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(flag);
            flag!.SetValue(Window, true);
            Window.Close();
        }
        finally
        {
            Host.Child = null;
            _application.Resources.MergedDictionaries.Remove(_languageDictionary);
            ThemeService.Apply(ThemeMode.Dark);
        }
    }
}

internal sealed class MetricsPreviewCommand : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public int Calls { get; private set; }
    public bool Enabled { get; set; } = true;
    public bool CanExecute(object? parameter) => Enabled;
    public void Execute(object? parameter) => Calls++;
}

/// <summary>纯内存绑定源；命令仅计数，不启动测速、不访问任何服务或文件。</summary>
internal sealed class MetricsPreviewStub : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public MetricsPreviewStub(MetricsPreviewProfile profile, string mode, string language)
    {
        ShowDownloadMetrics = mode != "upload";
        ShowUploadMetrics = mode != "download";
        ShowTotalMetrics = mode == "full";
        DownloadMbps = mode == "upload" ? null : profile.DownloadMbps;
        UploadMbps = mode == "download" ? null : profile.UploadMbps;
        ElapsedSeconds = profile.ElapsedSeconds;
        LatencyMs = profile.LatencyMs;
        JitterMs = profile.JitterMs;
        WanLatencyMs = profile.WanLatencyMs;
        PacketLossDisplay = profile.PacketLossDisplay;
        PacketLossDetail = (language == "en-US" ? "Recv " : "收 ") + profile.LossReceived + "/" + profile.LossSent;
        PacketLossLevel = profile.PacketLossLevel;
        PacketLossPercent = profile.PacketLossPercent;
        TotalBytes = profile.TotalBytes;
        var english = language == "en-US";
        StatusText = english ? "Testing" : "测速中";
        ChartAdapterOptions.Add(english ? "Combined" : "合计");
        ChartAdapterOptions.Add(english ? "Ethernet" : "以太网");
        SelectedChartAdapter = ChartAdapterOptions[0];
        AllAdapterRates.Add(new AdapterRateItem
        {
            Name = ChartAdapterOptions[1], IpAddress = "192.0.2.24", StatusText = StatusText,
            DownloadMbps = DownloadMbps ?? 0, UploadMbps = UploadMbps ?? 0,
            LatencyMs = LatencyMs, WanLatencyMs = WanLatencyMs, JitterMs = 2
        });
        DownloadChartSeries = new ObservableCollection<ISeries>
        {
            new LineSeries<double> { Values = new double[] { 185, 214, 246, 272, 286.4 }, Stroke = new SolidColorPaint(new SKColor(0x4C, 0xC2, 0xFF), 2), Fill = null, GeometrySize = 0 }
        };
        UploadChartSeries = new ObservableCollection<ISeries>
        {
            new LineSeries<double> { Values = new double[] { 22, 29, 34, 39, 42.7 }, Stroke = new SolidColorPaint(new SKColor(0xD6, 0x33, 0x84), 2), Fill = null, GeometrySize = 0 }
        };
        XAxes = new[] { new Axis { TextSize = 10, LabelsPaint = new SolidColorPaint(new SKColor(160, 160, 160)) } };
        YAxes = new[] { new Axis { TextSize = 10, LabelsPaint = new SolidColorPaint(new SKColor(160, 160, 160)) } };
    }

    public bool IsTesting { get; set; } = true;
    public bool IsPreparing { get; set; }
    public bool IsBusy => IsTesting || IsPreparing;
    public string StatusText { get; set; }
    public TestMode SelectedMode { get; set; } = TestMode.Download;
    public ObservableCollection<SpeedTestProfile> Profiles { get; } = new();
    public SpeedTestProfile? SelectedProfile { get; set; }
    private UserControl? _currentPage;
    public UserControl? CurrentPage { get => _currentPage; set => SetProperty(ref _currentPage, value); }
    public ObservableCollection<AdapterSelectionItem> AdapterSelectionItems { get; } = new();
    public int SelectedAdapterCount => AdapterSelectionItems.Count(item => item.IsSelected);
    public string? AdapterError { get; set; }
    public string? ProfileError { get; set; }
    public bool HasRecentResult { get; set; }
    public double? RecentDownloadMbps => HasRecentResult ? DownloadMbps : null;
    public double? RecentUploadMbps => HasRecentResult ? UploadMbps : null;
    public double RecentLatencyMs => LatencyMs ?? 0;
    public string RecentPacketLossDisplay => PacketLossDisplay;
    public bool ShowDownloadMetrics { get; set; }
    public bool ShowUploadMetrics { get; set; }
    public bool ShowTotalMetrics { get; set; }
    public double? DownloadMbps { get; set; }
    public double? UploadMbps { get; set; }
    public double? TotalRateMbps => DownloadMbps.HasValue || UploadMbps.HasValue ? (DownloadMbps ?? 0) + (UploadMbps ?? 0) : null;
    public double? ElapsedSeconds { get; set; }
    public double? LatencyMs { get; set; }
    public double? JitterMs { get; set; }
    public double? WanLatencyMs { get; set; }
    public string PacketLossDisplay { get; set; }
    public string PacketLossDetail { get; set; }
    public int PacketLossLevel { get; set; }
    public double? PacketLossPercent { get; set; }
    public long? TotalBytes { get; set; }
    public int ActiveThreadCount { get; set; } = 8;
    public ObservableCollection<string> ChartAdapterOptions { get; } = new();
    public string SelectedChartAdapter { get; set; }
    public ObservableCollection<object> AllAdapterRates { get; } = new();
    public ObservableCollection<object> Adapters { get; } = new();
    public ObservableCollection<ISeries> DownloadChartSeries { get; }
    public ObservableCollection<ISeries> UploadChartSeries { get; }
    public Axis[] XAxes { get; }
    public Axis[] YAxes { get; }
    public MetricsPreviewCommand StartSelectedTestCommand { get; } = new();
    public MetricsPreviewCommand StartDownloadTestCommand { get; } = new();
    public MetricsPreviewCommand StartUploadTestCommand { get; } = new();
    public MetricsPreviewCommand StartFullTestCommand { get; } = new();
    public MetricsPreviewCommand CancelTestCommand { get; } = new();
    public MetricsPreviewCommand ExportResultCommand { get; } = new();
    public MetricsPreviewCommand RefreshAdaptersCommand { get; } = new();
    public MetricsPreviewCommand ClosePageCommand { get; } = new();
    public MetricsPreviewCommand OpenHistoryCommand { get; } = new();
    public MetricsPreviewCommand OpenProfileConfigCommand { get; } = new();
    public MetricsPreviewCommand OpenSettingsCommand { get; } = new();
    public MetricsPreviewCommand OpenWebServerCommand { get; } = new();
    public MetricsPreviewCommand OpenMoreCommand { get; } = new();
    public MetricsPreviewCommand OpenEulaCommand { get; } = new();
    public MetricsPreviewCommand OpenLicensesCommand { get; } = new();
    public MetricsPreviewCommand OpenAboutCommand { get; } = new();
}
