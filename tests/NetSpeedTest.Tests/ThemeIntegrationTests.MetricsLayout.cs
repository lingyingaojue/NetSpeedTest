using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using NetSpeedTest.Services;
using NetSpeedTest.Views;
using SkiaSharp;
using Xunit;

namespace NetSpeedTest.Tests;

// 真实 MainWindow XAML/绑定/主题资源布局回归，复用 ThemeIntegrationTests 的唯一 WPF STA fixture。
// 只做内存 Measure/Arrange：不调用 MainWindow.Show、不创建 HWND、不注册托盘、不访问生产数据目录。
public partial class ThemeIntegrationTests
{
    private static readonly (string Name, double Width, double Height)[] MetricsSizes =
    {
        ("1180x800", 1180, 800),
        ("1000x640", 1000, 640),
    };

    private static readonly (string Name, ThemeMode Theme)[] MetricsThemes =
    {
        ("dark", ThemeMode.Dark),
        ("light", ThemeMode.Light),
    };

    private static readonly string[] MetricsLanguages = { "zh-CN", "en-US" };
    private static readonly string[] MetricsProfiles = { "normal", "gbps", "long" };
    private static readonly string[] MetricsModes = { "full", "download", "upload" };

    private static readonly string[] MetricNames =
    {
        "MetricDownload", "MetricUpload", "MetricTotal", "MetricDuration", "MetricLan", "MetricJitter", "MetricWan", "MetricPacketLoss", "MetricTraffic"
    };

    private static readonly string[] LowerMetricNames =
    {
        "MetricDuration", "MetricLan", "MetricJitter", "MetricWan", "MetricPacketLoss", "MetricTraffic"
    };

    private static readonly MetricsPreviewProfile[] MetricsPreviewProfiles =
    {
        new("normal", 286.40, 42.70, 12.3, 23.0, 31.5, "2 ms", "0.0%", 0, 0.0, 18_874_368, "20", "20"),
        new("gbps", 100_000.0, 1_000_000.0, 12.3, 23.0, 31.5, "2 ms", "0.0%", 0, 0.0, 18_874_368, "30", "30"),
        new("long", 286.40, 42.70, 359_999.9, 1_234_567.0, 9_876_543.0, "7654321 ms", "12.3%", 1, 12.3, 9_876_543_210_987_654, "123456", "123457"),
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
    public void Live_metrics_use_real_WPF_layout_without_overlap_or_intrusion(
        string sizeName, double width, double height, string themeName, string languageName, string profileName, string modeName)
    {
        var theme = MetricsThemes.Single(pair => pair.Name == themeName).Theme;
        var profile = MetricsPreviewProfiles.Single(candidate => candidate.Name == profileName);
        var caseName = $"{sizeName}/{themeName}/{languageName}/{profileName}/{modeName}";

        _wpf.Run(() =>
        {
            using var host = new MetricsPreviewHost(_wpf.Application, width, height, theme, languageName, profile, modeName);
            var root = host.Root;
            var window = host.Window;
            var rootRect = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            Assert.True(Math.Abs(root.ActualWidth - width) < 0.05, $"{caseName}: 客户区宽度应为 {width}，实际 {root.ActualWidth:F3}");
            Assert.True(Math.Abs(root.ActualHeight - height) < 0.05, $"{caseName}: 客户区高度应为 {height}，实际 {root.ActualHeight:F3}");

            var metrics = host.Find<StackPanel>("MetricsPanel");
            var primary = host.Find<Grid>("PrimaryMetricsPanel");
            var secondary = host.Find<Grid>("SecondaryMetricsPanel");
            var chart = host.Find<Grid>("ChartGrid");
            var metricsRect = BoundsInRoot(metrics, root);
            var primaryRect = BoundsInRoot(primary, root);
            var secondaryRect = BoundsInRoot(secondary, root);
            var chartRect = BoundsInRoot(chart, root);

            Assert.True(ContainsWidth(rootRect, metricsRect), $"{caseName}: 指标容器超出客户区水平范围 {Fmt(metricsRect)}");
            Assert.True(Contains(metricsRect, primaryRect), $"{caseName}: 主指标组 {Fmt(primaryRect)} 应在指标容器 {Fmt(metricsRect)} 内");
            Assert.True(Contains(metricsRect, secondaryRect), $"{caseName}: 次要指标组 {Fmt(secondaryRect)} 应在指标容器 {Fmt(metricsRect)} 内");
            Assert.True(primaryRect.Bottom <= secondaryRect.Top + 0.05, $"{caseName}: 主指标应在次要指标之上且不重叠");
            Assert.True(secondaryRect.Top - primaryRect.Bottom <= 14.05, $"{caseName}: 两层间距应保持 12 DIP 左右（实测 {secondaryRect.Top - primaryRect.Bottom:F2}）");
            Assert.True(ContainsWidth(rootRect, chartRect), $"{caseName}: 图表区超出客户区水平范围 {Fmt(chartRect)}");
            Assert.True(chartRect.Top >= metricsRect.Bottom - 0.05, $"{caseName}: 图表不应与指标区重叠");

            // 主指标 3 等宽列（星号 + 12 DIP 间隔）
            Assert.Equal(5, primary.ColumnDefinitions.Count);
            Assert.Equal(3, primary.Children.OfType<Border>().Count());
            var primaryWidths = new[] { 0, 2, 4 }.Select(index => primary.ColumnDefinitions[index].ActualWidth).ToArray();
            Assert.True(primaryWidths.Max() - primaryWidths.Min() < 0.25, $"{caseName}: 主指标三列应等宽，实际 {string.Join(",", primaryWidths.Select(v => v.ToString("F2")))}");

            // 次要指标 3 列 × 2 行，共 6 个网格单元
            Assert.Equal(5, secondary.ColumnDefinitions.Count);
            Assert.Equal(3, secondary.RowDefinitions.Count);
            Assert.Equal(6, secondary.Children.OfType<Border>().Count());

            var expectedVisible = ExpectedVisibleMetricNames(modeName);
            var actualVisible = MetricNames.Where(name => IsEffectivelyVisible(host.Find<FrameworkElement>(name), root)).ToArray();
            Assert.Equal(expectedVisible, actualVisible);
            Assert.Equal(modeName == "full" ? 3 : 1, primary.Children.OfType<Border>().Count(b => IsEffectivelyVisible(b, root)));
            Assert.Equal(6, secondary.Children.OfType<Border>().Count(b => IsEffectivelyVisible(b, root)));
            foreach (var hiddenName in MetricNames.Except(actualVisible))
            {
                var hidden = host.Find<FrameworkElement>(hiddenName);
                Assert.False(IsEffectivelyVisible(hidden, root), $"{caseName}: 不可见项 {hiddenName} 不应显示");
                var hiddenCard = FindAncestor<Border>(hidden);
                Assert.NotNull(hiddenCard);
                Assert.Equal(Visibility.Collapsed, hiddenCard!.Visibility);
                Assert.True(hiddenCard.ActualWidth <= 0.01 && hiddenCard.ActualHeight <= 0.01, $"{caseName}: 不可见项 {hiddenName} 的卡片不应占布局空间");
            }

            var itemRects = new Dictionary<string, Rect>();
            foreach (var name in actualVisible)
            {
                var item = host.Find<StackPanel>(name);
                var rect = BoundsInRoot(item, root);
                itemRects[name] = rect;
                Assert.True(item.ActualWidth > 0 && item.ActualHeight > 0, $"{caseName}: {name} 应有正尺寸");
                Assert.True(ContainsWidth(rootRect, rect), $"{caseName}: {name} 水平超出客户区 {Fmt(rect)}");
                var ownPanel = name is "MetricDownload" or "MetricUpload" or "MetricTotal" ? primaryRect : secondaryRect;
                Assert.True(Contains(ownPanel, rect), $"{caseName}: {name} 超出自己的层容器：{Fmt(rect)} / {Fmt(ownPanel)}");

                var texts = item.Children.OfType<TextBlock>().ToList();
                Assert.InRange(texts.Count, 2, 3);
                foreach (var tb in texts)
                {
                    Assert.True(IsEffectivelyVisible(tb, root), $"{caseName}: {name} 文字应实际可见");
                    Assert.True(tb.ActualWidth > 0 && tb.ActualHeight > 0, $"{caseName}: {name} 文字应有正尺寸");
                    var textRect = BoundsInRoot(tb, root);
                    Assert.True(Contains(rect, textRect), $"{caseName}: {name} 文字 {Fmt(textRect)} 超出本项 {Fmt(rect)}（'{ActualText(tb)}'）");
                    Assert.Equal(TextWrapping.Wrap, tb.TextWrapping);
                    Assert.Equal(TextTrimming.None, tb.TextTrimming);
                    var formatted = FormatText(tb, ActualText(tb));
                    formatted.MaxTextWidth = Math.Max(1.0, tb.ActualWidth + 0.05);
                    Assert.True(tb.ActualHeight + 0.75 >= formatted.Height,
                        $"{caseName}: {name} 文本高度不足，可能被裁切：actual={tb.ActualHeight:F2}, required={formatted.Height:F2}");
                }
            }

            AssertNoPairwiseOverlap(itemRects, $"{caseName}: 指标项");
        });
    }

    [Theory]
    [InlineData(1180, 800, "dark")]
    [InlineData(1000, 640, "dark")]
    [InlineData(1000, 640, "light")]
    public void Idle_dashboard_hero_cards_fit_without_overlap(double width, double height, string themeName)
    {
        var theme = MetricsThemes.Single(pair => pair.Name == themeName).Theme;
        _wpf.Run(() =>
        {
            using var host = new MetricsPreviewHost(_wpf.Application, width, height, theme, "zh-CN", MetricsPreviewProfiles[0], "full", idle: true);
            var root = host.Root;
            var rootRect = new Rect(0, 0, root.ActualWidth, root.ActualHeight);
            var heroStyle = Assert.IsType<Style>(_wpf.Application.TryFindResource("HeroTileButtonStyle"));
            var heroButtons = FindVisualDescendants<Button>(root).Where(button => ReferenceEquals(button.Style, heroStyle) && IsEffectivelyVisible(button, root)).ToList();
            Assert.Equal(3, heroButtons.Count);
            var heroRects = heroButtons.Select(button => BoundsInRoot(button, root)).ToList();
            Assert.True(heroRects.Max(r => r.Width) - heroRects.Min(r => r.Width) < 0.25, $"主操作按钮应等宽：{string.Join(",", heroRects.Select(r => r.Width.ToString("F2")))}");
            Assert.True(Contains(rootRect, heroRects[0]), $"第 1 个主操作按钮超出客户区：{Fmt(heroRects[0])}");
            Assert.True(heroRects[0].Right <= heroRects[1].Left + 0.05 && heroRects[1].Right <= heroRects[2].Left + 0.05, "三个主操作按钮不应重叠");
            foreach (var rect in heroRects.Skip(1))
                Assert.True(Contains(rootRect, rect), $"主操作按钮超出客户区：{Fmt(rect)}");

            var checkBoxes = FindVisualDescendants<CheckBox>(root).Where(box => IsEffectivelyVisible(box, root)).ToList();
            Assert.NotEmpty(checkBoxes);
            foreach (var box in checkBoxes)
                Assert.True(ContainsWidth(rootRect, BoundsInRoot(box, root)), "网卡复选框不应超出窗口水平范围");
        });
    }

    private static string[] ExpectedVisibleMetricNames(string mode) => mode switch
    {
        "download" => new[] { "MetricDownload", "MetricDuration", "MetricLan", "MetricJitter", "MetricWan", "MetricPacketLoss", "MetricTraffic" },
        "upload" => new[] { "MetricUpload", "MetricDuration", "MetricLan", "MetricJitter", "MetricWan", "MetricPacketLoss", "MetricTraffic" },
        _ => MetricNames,
    };

    private static T? FindAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        var current = VisualTreeHelper.GetParent(element) ?? LogicalTreeHelper.GetParent(element);
        while (current is not null)
        {
            if (current is T typed) return typed;
            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
        }
        return null;
    }

    private static bool IsEffectivelyVisible(FrameworkElement element, FrameworkElement root)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible) return false;
            if (ReferenceEquals(current, root)) return true;
            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
        }
        return element.IsVisible;
    }

    private static Rect BoundsInRoot(FrameworkElement element, FrameworkElement root)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) return Rect.Empty;
        return element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
    }

    private static FormattedText FormatText(TextBlock text, string actualText)
    {
        var dpi = VisualTreeHelper.GetDpi(text);
        return new FormattedText(
            actualText,
            System.Globalization.CultureInfo.GetCultureInfo("zh-CN"),
            text.FlowDirection,
            new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
            text.FontSize,
            Brushes.Black,
            dpi.PixelsPerDip);
    }

    private static string ActualText(TextBlock text)
    {
        if (!string.IsNullOrEmpty(text.Text)) return text.Text;
        return text.Inlines.OfType<System.Windows.Documents.Run>().Aggregate(string.Empty, (current, run) => current + run.Text);
    }

    private static bool Contains(Rect outer, Rect inner)
        => !inner.IsEmpty && inner.Left >= outer.Left - 0.05 && inner.Top >= outer.Top - 0.05 && inner.Right <= outer.Right + 0.05 && inner.Bottom <= outer.Bottom + 0.05;

    private static bool ContainsWidth(Rect outer, Rect inner)
        => !inner.IsEmpty && inner.Left >= outer.Left - 0.05 && inner.Right <= outer.Right + 0.05;

    private static void AssertNoPairwiseOverlap(IReadOnlyDictionary<string, Rect> geometry, string context)
    {
        var entries = geometry.ToList();
        for (var first = 0; first < entries.Count; first++)
            for (var second = first + 1; second < entries.Count; second++)
            {
                var a = entries[first].Value;
                var b = entries[second].Value;
                if (a.IsEmpty || b.IsEmpty) continue;
                var overlapWidth = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                var overlapHeight = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
                Assert.False(overlapWidth > 0.05 && overlapHeight > 0.05,
                    $"{context}: {entries[first].Key} 与 {entries[second].Key} 重叠 {overlapWidth:F2}x{overlapHeight:F2}");
            }
    }

    private static string Fmt(Rect rect) => rect.IsEmpty ? "<empty>" : $"({rect.Left:F2},{rect.Top:F2}) {rect.Width:F2}x{rect.Height:F2}";

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed) yield return typed;
            foreach (var descendant in FindVisualDescendants<T>(child)) yield return descendant;
        }
    }
}

internal sealed record MetricsPreviewProfile(
    string Name, double DownloadMbps, double UploadMbps, double ElapsedSeconds, double LatencyMs, double WanLatencyMs,
    string JitterText, string PacketLossDisplay, int PacketLossLevel, double PacketLossPercent, long TotalBytes, string LossReceived, string LossSent);

/// <summary>
/// 仅布局用的生产 MainWindow 宿主：真实构造 MainWindow 后立即脱离 Window，不 Show、无 HWND、无托盘注册；
/// 关闭时仅清除构造函数注册的本地订阅，并移除临时语言字典、恢复 Dark。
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

    public MetricsPreviewHost(Application application, double width, double height, ThemeMode theme, string language, MetricsPreviewProfile profile, string mode, bool idle = false)
    {
        _application = application;
        ThemeService.Apply(theme);
        _languageDictionary = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/NetSpeedTest;component/Languages/Strings.{language}.xaml", UriKind.Absolute)
        };
        application.Resources.MergedDictionaries.Insert(0, _languageDictionary);

        Stub = new MetricsPreviewStub(profile, mode, language) { IsTesting = !idle };
        Assert.Same(typeof(MainWindow).Assembly, Application.ResourceAssembly);
        Window = new MainWindow { DataContext = Stub };
        Root = Assert.IsAssignableFrom<FrameworkElement>(Window.Content);
        Window.Content = null;
        Root.DataContext = Stub;
        var jitter = Assert.IsType<TextBlock>(Window.FindName("JitterText"));
        jitter.Text = profile.JitterText;

        Host = new Border { Child = Root, Width = width, Height = height, DataContext = Stub };
        Host.Measure(new Size(width, height));
        Host.Arrange(new Rect(0, 0, width, height));
        Host.UpdateLayout();
        FlushDispatcher();
        Host.UpdateLayout();
    }

    public T Find<T>(string name) where T : FrameworkElement => Assert.IsAssignableFrom<T>(Window.FindName(name));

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

internal sealed class AdapterPreviewItem
{
    public string Name { get; set; } = "以太网";
    public string KindText { get; set; } = "Ethernet";
    public string IPAddress { get; set; } = "192.168.1.2";
    public bool IsSelected { get; set; } = true;
}

internal sealed class MetricsPreviewCommand : System.Windows.Input.ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) { }
}

/// <summary>纯内存、只读绑定源；命令为空操作，不启动测速、不访问服务或文件。</summary>
internal sealed class MetricsPreviewStub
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
        WanLatencyMs = profile.WanLatencyMs;
        PacketLossDisplay = profile.PacketLossDisplay;
        PacketLossDetail = (language == "en-US" ? "Recv " : "收 ") + profile.LossReceived + "/" + profile.LossSent;
        PacketLossLevel = profile.PacketLossLevel;
        PacketLossPercent = profile.PacketLossPercent;
        TotalBytes = profile.TotalBytes;
        SelectedChartAdapter = ChartAdapterOptions[0];
        DownloadChartSeries = new ObservableCollection<ISeries>
        {
            new LineSeries<double> { Values = new double[] { 185, 214, 246, 272, 286.4 }, Stroke = new SolidColorPaint(new SKColor(0x38, 0xBD, 0xF8), 2), Fill = null, GeometrySize = 0 }
        };
        UploadChartSeries = new ObservableCollection<ISeries>
        {
            new LineSeries<double> { Values = new double[] { 22, 29, 34, 39, 42.7 }, Stroke = new SolidColorPaint(new SKColor(0xC0, 0x84, 0xFC), 2), Fill = null, GeometrySize = 0 }
        };
        XAxes = new[] { new Axis { TextSize = 10, LabelsPaint = new SolidColorPaint(new SKColor(160, 160, 160)) } };
        YAxes = new[] { new Axis { TextSize = 10, LabelsPaint = new SolidColorPaint(new SKColor(160, 160, 160)) } };
    }

    public bool IsTesting { get; set; } = true;
    public string StatusText { get; set; } = "就绪 · 隔离内存布局桩";
    public ObservableCollection<object> Profiles { get; } = new();
    public object? SelectedProfile { get; set; }
    public object? CurrentPage => null;
    public ObservableCollection<object> AdapterSelectionItems { get; } = new() { new AdapterPreviewItem() };
    public bool HasRecentResult { get; set; } = false;
    public double? RecentDownloadMbps => null;
    public double? RecentUploadMbps => null;
    public double RecentLatencyMs => 0;
    public string RecentPacketLossDisplay => "--";
    public bool ShowDownloadMetrics { get; set; }
    public bool ShowUploadMetrics { get; set; }
    public bool ShowTotalMetrics { get; set; }
    public double? DownloadMbps { get; set; }
    public double? UploadMbps { get; set; }
    public double? TotalRateMbps => DownloadMbps.HasValue || UploadMbps.HasValue ? (DownloadMbps ?? 0) + (UploadMbps ?? 0) : null;
    public double? ElapsedSeconds { get; set; }
    public double? LatencyMs { get; set; }
    public double? WanLatencyMs { get; set; }
    public string PacketLossDisplay { get; set; }
    public string PacketLossDetail { get; set; }
    public int PacketLossLevel { get; set; }
    public double? PacketLossPercent { get; set; }
    public long? TotalBytes { get; set; }
    public int ActiveThreadCount { get; set; } = 8;
    public ObservableCollection<string> ChartAdapterOptions { get; } = new() { "合计（隔离桩）" };
    public string SelectedChartAdapter { get; set; }
    public ObservableCollection<object> AllAdapterRates { get; } = new();
    public ObservableCollection<object> Adapters { get; } = new();
    public ObservableCollection<ISeries> DownloadChartSeries { get; }
    public ObservableCollection<ISeries> UploadChartSeries { get; }
    public Axis[] XAxes { get; }
    public Axis[] YAxes { get; }
    public MetricsPreviewCommand StartDownloadTestCommand { get; } = new();
    public MetricsPreviewCommand StartUploadTestCommand { get; } = new();
    public MetricsPreviewCommand StartFullTestCommand { get; } = new();
    public MetricsPreviewCommand CancelTestCommand { get; } = new();
    public MetricsPreviewCommand ExportResultCommand { get; } = new();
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
