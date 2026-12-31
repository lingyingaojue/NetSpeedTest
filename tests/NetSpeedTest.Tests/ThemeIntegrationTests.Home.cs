using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.ViewModels;
using NetSpeedTest.Views;
using Xunit;
using FluentButton = Wpf.Ui.Controls.Button;

namespace NetSpeedTest.Tests;

public partial class ThemeIntegrationTests
{
    public static IEnumerable<object[]> DesktopLayoutCases()
    {
        foreach (var (size, _, _) in MetricsSizes)
        foreach (var (theme, _) in MetricsThemes)
        foreach (var language in MetricsLanguages)
            yield return new object[] { size, theme, language };
    }

    [Theory]
    [MemberData(nameof(DesktopLayoutCases))]
    public void Home_uses_one_localized_default_action_and_real_two_way_mode_and_adapter_selection(
        string size, string theme, string language)
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost(size, theme, language);
            var root = host.Root;
            SavePreview(host, "home", size, theme, language);
            Assert.True(IsEffectivelyVisible(host.Find<Grid>("HomePanel"), root));
            Assert.False(IsEffectivelyVisible(host.Find<StackPanel>("MetricsPanel"), root));
            var start = host.Find<FluentButton>("StartButton");
            AssertHittable(start, root);
            Assert.True(start.IsDefault);
            Assert.Same(host.Stub.StartSelectedTestCommand, start.Command);
            var label = Assert.Single(FindVisualChildren<TextBlock>(start), tb => ActualText(tb) == (language == "en-US" ? "Start test" : "开始测速"));
            Assert.Equal(Colors.White, ColorOf(label.Foreground));
            Assert.Equal(ColorOf((Brush)root.FindResource("PrimaryActionBrush")), ColorOf(start.Background));
            Assert.True(ContrastRatio(ColorOf(label.Foreground), ColorOf(start.Background)) >= 3.0);

            var mode = host.Find<ListBox>("ModeSelector");
            Assert.Equal(TestMode.Download, mode.SelectedValue);
            var mark = host.Find<System.Windows.Shapes.Path>("DirectionMark");
            var directions = new HashSet<string>();
            var items = mode.Items.Cast<ListBoxItem>().ToList();
            Assert.Equal(new[] { TestMode.Download, TestMode.Upload, TestMode.Full }, items.Select(item => (TestMode)item.Tag));
            for (var index = 0; index < items.Count; index++)
            {
                AssertHittable(items[index], root);
                mode.SelectedIndex = index;
                host.Layout();
                Assert.Equal(items[index].Tag, host.Stub.SelectedMode);
                Assert.True(directions.Add(mark.Data.ToString()), "三种模式的方向标记应各不相同");
                var stroke = host.Stub.SelectedMode == TestMode.Upload ? "UploadChartStroke" : "DownloadChartStroke";
                Assert.Equal(ColorOf((Brush)root.FindResource(stroke)), ColorOf(mark.Stroke));
                Assert.Equal(0, host.Stub.StartSelectedTestCommand.Calls);
            }
            var profile = Assert.Single(FindVisualChildren<ComboBox>(root), box => ReferenceEquals(box.ItemsSource, host.Stub.Profiles));
            AssertHittable(profile, root);
            Assert.Same(host.Stub.SelectedProfile, profile.SelectedItem);
            var adapters = host.Find<ItemsControl>("AdapterList");
            var checkBoxes = FindVisualChildren<CheckBox>(adapters).ToList();
            Assert.Equal(2, checkBoxes.Count);
            Assert.True(checkBoxes[0].IsChecked);
            Assert.False(checkBoxes[1].IsChecked);
            Assert.Contains(FindVisualChildren<TextBlock>(checkBoxes[0]), t => t.Text == "1.0 Gbps");
            Assert.Contains(FindVisualChildren<TextBlock>(checkBoxes[1]), t => t.Text == "866 Mbps");
            AssertHittable(checkBoxes[0], root);
            checkBoxes[0].SetCurrentValue(ToggleButton.IsCheckedProperty, false);
            host.Layout();
            Assert.False(host.Stub.AdapterSelectionItems[0].IsSelected);
            var recent = host.Find<Border>("RecentResults");
            Assert.True(IsEffectivelyVisible(recent, root));
            AssertHittable(Assert.Single(FindVisualChildren<Button>(recent), button => ReferenceEquals(button.Command, host.Stub.ExportResultCommand)), root);
            var controls = new FrameworkElement[] { mode, start, profile, adapters, recent };
            AssertNoPairwiseOverlap(controls.Select(e => (e.Name, BoundsInRoot(e, root), BoundsInRoot(e, root))).ToList(), $"{size}/{theme}/{language} 主操作");
        });
    }

    [Theory]
    [MemberData(nameof(DesktopLayoutCases))]
    public void No_adapter_and_no_profile_surface_actionable_messages_without_a_fake_previous_result(
        string size, string theme, string language)
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost(size, theme, language, stub =>
            {
                stub.HasRecentResult = false;
                stub.AdapterSelectionItems.Clear();
                stub.SelectedProfile = null;
                stub.Profiles.Clear();
                stub.StartSelectedTestCommand.Enabled = false;
                stub.AdapterError = language == "zh-CN" ? "未找到可用的网络适配器" : "No network adapters available";
                stub.ProfileError = language == "zh-CN" ? "请添加下载地址" : "Add a download URL";
            });
            SavePreview(host, "empty", size, theme, language);
            Assert.False(IsEffectivelyVisible(host.Find<Border>("RecentResults"), host.Root));
            Assert.False(host.Find<FluentButton>("StartButton").IsEnabled);
            var refresh = host.Find<Button>("RefreshAdapters");
            var manage = host.Find<Button>("ManageProfiles");
            AssertHittable(refresh, host.Root);
            AssertHittable(manage, host.Root);
            Assert.Same(host.Stub.RefreshAdaptersCommand, refresh.Command);
            Assert.Same(host.Stub.OpenProfileConfigCommand, manage.Command);
            foreach (var text in new[] { host.Stub.AdapterError, host.Stub.ProfileError })
                Assert.Contains(FindVisualChildren<TextBlock>(host.Root), label =>
                    IsEffectivelyVisible(label, host.Root) && ActualText(label) == text && !BoundsInRoot(label, host.Root).IsEmpty);
        });
    }

    [Fact]
    public void Compact_navigation_keeps_nine_accessible_targets_and_gives_space_back_to_content()
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost("1000x563", "light", "en-US");
            var toggle = host.Find<ToggleButton>("CompactNavigation");
            var panel = host.Find<Border>("NavigationPane");
            var home = host.Find<Grid>("HomePanel");
            var expandedWidth = home.ActualWidth;
            var expandedPaneWidth = panel.ActualWidth;
            Assert.Same(toggle, panel.FindName(nameof(MainWindow.CompactNavigation)));
            AssertHittable(toggle, host.Root);
            toggle.IsChecked = true;
            host.Layout();
            var reclaimed = expandedPaneWidth - panel.ActualWidth;
            Assert.True(reclaimed > 100, $"导航宽度：{expandedPaneWidth} → {panel.ActualWidth}");
            Assert.Equal(reclaimed, home.ActualWidth - expandedWidth, 1);
            AssertHittable(toggle, host.Root);
            foreach (var button in NavigationButtons(host))
            {
                AssertHittable(button, host.Root);
                var label = Assert.IsType<TextBlock>(button.Content);
                Assert.Equal(Visibility.Collapsed, label.Visibility);
                Assert.False(string.IsNullOrWhiteSpace(label.Text));
                Assert.Equal(label.Text, System.Windows.Automation.AutomationProperties.GetName(button));
                Assert.Equal(label.Text, button.ToolTip);
                var icon = Assert.IsType<Wpf.Ui.Controls.SymbolIcon>(button.Icon);
                Assert.True(Contains(BoundsInRoot(panel, host.Root), BoundsInRoot(icon, host.Root)));
            }
            SavePreview(host, "compact", "1000x563", "light", "en-US");
            toggle.IsChecked = false;
            host.Layout();
            Assert.Equal(expandedWidth, home.ActualWidth);
            Assert.All(NavigationButtons(host), b => Assert.Equal(Visibility.Visible, Assert.IsType<TextBlock>(b.Content).Visibility));
        });
    }

    [Fact]
    public void Many_long_adapter_names_scroll_locally_without_pushing_start_or_export_off_screen()
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost("1000x563", "light", "en-US", stub =>
            {
                for (var index = 0; index < 20; index++)
                    stub.AdapterSelectionItems.Add(Adapter($"Ethernet {index} {new string('W', 120)}", null, false));
            });
            var root = host.Root;
            var adapters = host.Find<ItemsControl>("AdapterList");
            var rows = FindVisualChildren<CheckBox>(adapters).ToList();
            Assert.Equal(22, rows.Count);
            var scroll = Ancestors(rows[0]).OfType<ScrollViewer>().First(viewer => viewer.ScrollableHeight > 0);
            Assert.Equal(0, scroll.ScrollableWidth);
            AssertHittable(rows[0], root);
            scroll.ScrollToEnd();
            host.Layout();
            AssertHittable(rows[^1], root);
            AssertHittable(host.Find<FluentButton>("StartButton"), root);
            AssertHittable(Assert.Single(FindVisualChildren<Button>(host.Find<Border>("RecentResults")),
                button => ReferenceEquals(button.Command, host.Stub.ExportResultCommand)), root);
        });
    }

    [Fact]
    public void Preparing_locks_navigation_profile_and_repeated_launch_before_testing_begins()
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost("1000x563", "dark", "zh-CN", stub => stub.IsPreparing = true);
            Assert.False(host.Stub.IsTesting);
            Assert.All(NavigationButtons(host), button => Assert.False(button.IsEnabled));
            Assert.False(host.Find<FluentButton>("StartButton").IsEnabled);
            Assert.False(host.Find<ListBox>("ModeSelector").IsEnabled);
            Assert.False(Assert.Single(FindVisualChildren<ComboBox>(host.Root), box => ReferenceEquals(box.ItemsSource, host.Stub.Profiles)).IsEnabled);
        });
    }

    [Theory]
    [MemberData(nameof(DesktopLayoutCases))]
    public void Actual_embedded_pages_select_the_corresponding_sidebar_item_and_hide_the_default_action(
        string size, string theme, string language)
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost(size, theme, language);
            var root = host.Root;
            var stub = host.Stub;
            var buttons = NavigationButtons(host);
            Assert.All(buttons, button => AssertHittable(button, root));
            Assert.Same(stub.ClosePageCommand, Assert.Single(buttons, b => b.Tag is true).Command);
            var data = new PageSample(stub, language == "en-US");
            var pages = new (string Name, UserControl Page, MetricsPreviewCommand Command)[]
            {
                ("history", new HistoryPage { DataContext = data }, stub.OpenHistoryCommand),
                ("profiles", new ProfileConfigPage { DataContext = data }, stub.OpenProfileConfigCommand),
                ("settings", new SettingsPage { DataContext = data }, stub.OpenSettingsCommand),
                ("tools", new MorePage { DataContext = data }, stub.OpenMoreCommand),
                ("server", new WebServerPage { DataContext = data }, stub.OpenWebServerCommand),
                ("agreement", new EulaPage(), stub.OpenEulaCommand),
                ("licenses", new OpenSourceLicensesPage(), stub.OpenLicensesCommand),
                ("about", new AboutPage(), stub.OpenAboutCommand)
            };
            foreach (var (name, page, command) in pages)
            {
                stub.CurrentPage = page;
                host.Layout();
                SavePreview(host, name, size, theme, language);
                Assert.True(IsEffectivelyVisible(page, root) && page.ActualWidth > 0 && page.ActualHeight > 0,
                    $"{name} 应由实际页面内容承载控件显示");
                Assert.False(IsEffectivelyVisible(host.Find<FluentButton>("StartButton"), root));
                Assert.False(host.Find<FluentButton>("StartButton").IsDefault);
                var selected = Assert.Single(buttons, b => b.Tag is true);
                Assert.Same(command, selected.Command);
                Assert.Equal(ColorOf((Brush)root.FindResource("AccentSoftBrush")), ColorOf(selected.Background));
                Assert.Equal(ColorOf((Brush)root.FindResource("AccentBrush")), ColorOf(Assert.IsType<TextBlock>(selected.Content).Foreground));
            }
            stub.CurrentPage = null;
            host.Layout();
            Assert.Same(stub.ClosePageCommand, Assert.Single(buttons, b => b.Tag is true).Command);
            Assert.True(host.Find<FluentButton>("StartButton").IsDefault);
            AssertHittable(host.Find<FluentButton>("StartButton"), root);
        });
    }

    private static List<FluentButton> NavigationButtons(MetricsPreviewHost host)
    {
        var style = host.Root.FindResource("NstSidebarButtonStyle");
        var buttons = FindVisualChildren<FluentButton>(host.Root).Where(b => ReferenceEquals(b.Style, style)).ToList();
        Assert.Equal(9, buttons.Count);
        return buttons;
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject current)
    {
        for (var parent = VisualTreeHelper.GetParent(current); parent != null; parent = VisualTreeHelper.GetParent(parent))
            yield return parent;
    }

    private static void AssertHittable(FrameworkElement control, FrameworkElement root)
    {
        var rect = BoundsInRoot(control, root);
        var label = $"{control.GetType().Name} {control.Name} {Fmt(rect)}";
        Assert.True(control.IsEnabled && control.IsHitTestVisible && IsEffectivelyVisible(control, root), $"{label} 不可用");
        Assert.True(Contains(new Rect(root.RenderSize), rect), $"{label} 超出客户区");
        var center = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        // 在没有 PresentationSource 的宿主中 IsVisible 恒为 false；逐层过滤布局隐藏/显式穿透的元素，
        // 但不能忽略别的可见控件，即使它处于禁用状态也可能真正挡住鼠标。
        DependencyObject? hit = null;
        VisualTreeHelper.HitTest(root,
            candidate => candidate is UIElement ui && (ui.Visibility != Visibility.Visible || !ui.IsHitTestVisible)
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
            result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; },
            new PointHitTestParameters(center));
        var route = hit == null ? Array.Empty<DependencyObject>() : Ancestors(hit).Prepend(hit).ToArray();
        if (!route.Contains(control))
        {
            var path = string.Join(" ← ", route.Select(element => element is FrameworkElement e
                ? $"{e.GetType().Name}#{e.Name}({e.Visibility}, hit={e.IsHitTestVisible})" + (e is TextBlock text ? $" '{ActualText(text)}'" : "")
                : element.GetType().Name));
            Assert.Fail($"{label} 中点实际命中路径：{path}");
        }
    }

    private MetricsPreviewHost HomeHost(string size, string theme, string language, Action<MetricsPreviewStub>? configure = null)
    {
        var (_, width, height) = MetricsSizes.Single(s => s.Name == size);
        var english = language == "en-US";
        return new MetricsPreviewHost(_wpf.Application, width, height, MetricsThemes.Single(t => t.Name == theme).Theme,
            language, MetricsPreviewProfiles.Single(p => p.Name == "normal"), "full", stub =>
            {
                stub.IsTesting = false;
                stub.HasRecentResult = true;
                stub.StatusText = english ? "Ready" : "就绪";
                stub.Profiles.Add(new SpeedTestProfile
                {
                    Name = english ? "Default" : "默认配置",
                    DownloadUrls = ["https://example.org/sample"], UploadUrls = ["https://example.org/upload"]
                });
                stub.Profiles.Add(new SpeedTestProfile { Name = english ? "Office" : "办公网络" });
                stub.SelectedProfile = stub.Profiles[0];
                stub.AdapterSelectionItems.Add(Adapter(english ? "Ethernet" : "以太网", "192.0.2.24", true, 1_000_000_000));
                stub.AdapterSelectionItems.Add(Adapter("Wi-Fi", "192.0.2.12", false, 866_000_000));
                configure?.Invoke(stub);
            });
    }

    private static AdapterSelectionItem Adapter(string name, string? ip, bool selected, long? linkSpeedBps = null) => new()
    {
        Adapter = new NetworkAdapterInfo { Name = name, IPAddress = ip, IsPhysical = true, LinkSpeedBps = linkSpeedBps }, IsSelected = selected
    };

    // 只给出可视区域的示意数据，不创建生产 App、读取用户历史、启动 Web 服务或调用网络工具。
    private sealed class PageSample : SpeedTestOptions
    {
        public PageSample(MetricsPreviewStub stub, bool english)
        {
            Profiles = stub.Profiles.ToArray();
            SelectedProfile = Profiles[0];
            StatusText = english ? "Running" : "运行中";
            LanStatusText = english ? "Local access only" : "仅限本机访问";
            Records = Enumerable.Range(0, 5).Select(index => new SpeedTestResult
            {
                Id = index + 1, Timestamp = new DateTime(2026, 12, 1, 14, 25, 0).AddHours(-index),
                NodeName = SelectedProfile.Name, TestType = LocalizationService.Get("Mode_Full"),
                DownloadMbps = 286.4 - index, UploadMbps = 42.7, AverageTotalMbps = 329.1 - index,
                NetworkAdapterName = stub.AdapterSelectionItems[0].Name, ThreadCount = 8, DurationSeconds = 12,
                LatencyMs = 23, WanLatencyMs = 32, PacketLoss = 0, TotalBytes = 493_650_000 - index * 1_500_000
            }).ToArray();
        }

        public string[] Categories { get; } = new[] { "Params", "Network", "Comp", "Ads", "Appearance" }
            .Select(key => LocalizationService.Get($"Set_Cat_{key}")).ToArray();
        public int SelectedCategoryIndex { get; set; }
        public SpeedTestProfile[] Profiles { get; }
        public SpeedTestProfile SelectedProfile { get; set; }
        public SpeedTestResult[] Records { get; }
        public SpeedTestResult? SelectedRecord { get; set; }
        public SpeedTestStats Stats { get; } = new() { TotalCount = 5, MaxDownloadMbps = 286.4, MaxUploadMbps = 42.7, AvgDownloadMbps = 284.4, MinLatencyMs = 23 };
        public int PageNumber => 1;
        public int TotalPages => 1;
        public bool HasHistory => Records.Length > 0;
        public bool IsLoading => false;
        public bool CanGoPrevious => false;
        public bool CanGoNext => false;
        public bool Enabled { get; set; } = true;
        public bool AllowLanAccess { get; set; }
        public string StatusText { get; }
        public string LanStatusText { get; }
        public string Url => "http://127.0.0.1:8080";
        public int PortModeIndex { get; set; }
        public int CustomPort { get; set; } = 8080;
        public int CurrentPort => 8080;
        public int SelectedTab { get; set; }
        public bool IsPinging => false;
        public string PingHost { get; set; } = "example.org";
        public int PingCount { get; set; } = 4;
        public string PingResult { get; set; } = "";
    }

    // 明确指定独立的绝对输出目录才渲染 PNG；平常的测试和 CI 不写截图。
    private static void SavePreview(MetricsPreviewHost host, string name, string size, string theme, string language)
    {
        var directory = Environment.GetEnvironmentVariable("NST_UI_PREVIEW_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Assert.True(Path.IsPathFullyQualified(directory), "NST_UI_PREVIEW_DIR 需要绝对路径");
        Directory.CreateDirectory(directory);
        var bitmap = name == "running" ? RenderLivePreview(host) : RenderPreview(host);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, $"{name}-{size}-{theme}-{language}.png"));
        encoder.Save(stream);
    }
}
