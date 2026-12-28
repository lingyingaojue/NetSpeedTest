using System.IO;
using System.Windows;
using System.Xml.Linq;
using NetSpeedTest.Views;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// 主窗口 Tidewrench 式布局（MIT）结构与绑定守卫。只读源文件 + 纯函数计算，不创建 Application 或窗口。
/// 运行时布局/主题资源加载由 ThemeIntegrationTests 的独立 STA 用例覆盖。
/// </summary>
public class MainWindowUiStructureTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Ui = "http://schemas.lepo.co/wpfui/2022/xaml";

    private static string MainWindowSource() => ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "MainWindow.xaml"));
    private static XDocument MainWindowXaml() => XDocument.Parse(MainWindowSource());

    private static IEnumerable<XElement> ElementsWithName(XDocument document, string name)
        => document.Root!.Descendants().Where(element => (string?)element.Attribute(Xaml + "Name") == name);

    [Fact]
    public void Root_is_ui_FluentWindow_with_tidewrench_window_size_and_68px_icon_rail()
    {
        var source = MainWindowSource();
        var document = MainWindowXaml();
        var root = document.Root!;

        Assert.Equal(Ui + "FluentWindow", root.Name);
        Assert.Equal("NetSpeedTest.Views.MainWindow", (string?)root.Attribute(Xaml + "Class"));
        Assert.Equal("NetSpeedTest", (string?)root.Attribute("Title"));
        Assert.Equal("/Resources/app.png", (string?)root.Attribute("Icon"));
        Assert.Equal("800", (string?)root.Attribute("Height"));
        Assert.Equal("1180", (string?)root.Attribute("Width"));
        Assert.Equal("640", (string?)root.Attribute("MinHeight"));
        Assert.Equal("1000", (string?)root.Attribute("MinWidth"));
        Assert.Equal("CenterScreen", (string?)root.Attribute("WindowStartupLocation"));
        Assert.Equal("CanResize", (string?)root.Attribute("ResizeMode"));
        Assert.Equal("{DynamicResource BackgroundBrush}", (string?)root.Attribute("Background"));
        Assert.Equal("True", (string?)root.Attribute("ExtendsContentIntoTitleBar"));
        Assert.Equal("None", (string?)root.Attribute("WindowBackdropType"));

        Assert.DoesNotContain("WindowChrome", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Click=", source, StringComparison.Ordinal);
        Assert.DoesNotContain("NavigationView", source, StringComparison.Ordinal);
        Assert.Empty(root.Descendants(Ui + "Button")); // 主窗口已完全改用 Tidewrench 原生 Button/RadioButton 模板。

        var layout = Assert.IsType<XElement>(root.Element(Wpf + "Grid"));
        Assert.Equal("{DynamicResource BgBrush}", (string?)layout.Attribute("Background"));
        Assert.Equal(new[] { "Auto", "*" }, layout.Element(Wpf + "Grid.RowDefinitions")!.Elements(Wpf + "RowDefinition").Select(r => (string?)r.Attribute("Height")).ToArray());
        Assert.Equal(new[] { "68", "*" }, layout.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition").Select(c => (string?)c.Attribute("Width")).ToArray());

        var titleBar = Assert.Single(root.Descendants(Ui + "TitleBar"));
        Assert.Equal("AppTitleBar", (string?)titleBar.Attribute(Xaml + "Name"));
        Assert.Equal("NetSpeedTest", (string?)titleBar.Attribute("Title"));
        Assert.Equal("0", (string?)titleBar.Attribute("Grid.Row"));
        Assert.Equal("2", (string?)titleBar.Attribute("Grid.ColumnSpan"));
        Assert.Empty(titleBar.Elements());
        Assert.Equal(layout, titleBar.Parent);

        var sidebar = layout.Elements(Wpf + "Border").Single(border => (string?)border.Attribute("Background") == "{DynamicResource GlassSidebarBrush}");
        Assert.Equal("1", (string?)sidebar.Attribute("Grid.Row"));
        Assert.Equal("0", (string?)sidebar.Attribute("Grid.Column"));
        var right = layout.Elements(Wpf + "Grid").Single(grid => (string?)grid.Attribute("Grid.Column") == "1");
        Assert.Equal("1", (string?)right.Attribute("Grid.Row"));
    }

    [Fact]
    public void InputBindings_and_converter_resources_are_unchanged()
    {
        var root = MainWindowXaml().Root!;
        var inputBindings = Assert.IsType<XElement>(root.Element(Ui + "FluentWindow.InputBindings"));
        var actual = inputBindings.Elements(Wpf + "KeyBinding")
            .Select(binding => (
                Key: (string?)binding.Attribute("Key") ?? string.Empty,
                Modifiers: (string?)binding.Attribute("Modifiers"),
                Command: (string?)binding.Attribute("Command") ?? string.Empty))
            .ToArray();
        var expected = new (string Key, string? Modifiers, string Command)[]
        {
            ("Enter", (string?)null, "{Binding StartDownloadTestCommand}"),
            ("Escape", (string?)null, "{Binding CancelTestCommand}"),
            ("D", "Ctrl", "{Binding StartDownloadTestCommand}"),
            ("U", "Ctrl", "{Binding StartUploadTestCommand}"),
            ("B", "Ctrl", "{Binding StartFullTestCommand}"),
        };
        Assert.Equal(expected, actual);

        var resources = Assert.IsType<XElement>(root.Element(Ui + "FluentWindow.Resources"));
        var keys = resources.Elements().Select(element => (string?)element.Attribute(Xaml + "Key")).ToHashSet();
        foreach (var key in new[]
                 {
                     "RateDisplayConverter", "BytesDisplayConverter", "DurationDisplayConverter", "LatencyDisplayConverter",
                     "BoolInverter", "NotNullConverter", "SpeedDisplayConverter", "BoolToVisibility"
                 })
        {
            Assert.Contains(key, keys);
        }
    }

    [Fact]
    public void Header_contains_brand_profile_selector_status_pill_and_shortcuts()
    {
        var root = MainWindowXaml().Root!;
        var layout = root.Element(Wpf + "Grid")!;
        var right = layout.Elements(Wpf + "Grid").Single(grid => (string?)grid.Attribute("Grid.Column") == "1");
        Assert.Equal(new[] { "Auto", "*" }, right.Element(Wpf + "Grid.RowDefinitions")!.Elements(Wpf + "RowDefinition").Select(r => (string?)r.Attribute("Height")).ToArray());

        var header = right.Elements(Wpf + "Grid").Single(grid => (string?)grid.Attribute("Grid.Row") == "0");
        var headerColumns = header.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition")
            .Select(c => (string?)c.Attribute("Width")).ToArray();
        Assert.Equal(new[] { "Auto", "Auto", "*", "Auto" }, headerColumns);
        Assert.Contains(header.Elements(Wpf + "TextBlock"), t => (string?)t.Attribute("Text") == "NetSpeedTest");

        var combo = Assert.Single(header.Descendants(Wpf + "ComboBox"));
        Assert.Equal("150", (string?)combo.Attribute("Width"));
        Assert.Equal("{Binding Profiles}", (string?)combo.Attribute("ItemsSource"));
        Assert.Equal("{Binding SelectedProfile}", (string?)combo.Attribute("SelectedItem"));

        var status = Assert.Single(header.Descendants(Wpf + "TextBlock"), t => (string?)t.Attribute("Text") == "{Binding StatusText}");
        var statusPill = Assert.IsType<XElement>(status.Parent!.Parent);
        Assert.Equal(Wpf + "Border", statusPill.Name);
        Assert.Equal("28", (string?)statusPill.Attribute("Height"));
        Assert.Equal("14", (string?)statusPill.Attribute("CornerRadius"));
        Assert.NotNull(statusPill.Element(Wpf + "StackPanel")!.Elements(Wpf + "Ellipse").SingleOrDefault());

        Assert.Contains(header.Elements(Wpf + "TextBlock"), t => (string?)t.Attribute("Text") == "Ctrl+D  ·  Ctrl+U  ·  Ctrl+B");
        Assert.Contains(header.Elements(Wpf + "StackPanel"), panel => panel.Elements(Wpf + "TextBlock").Any(t => (string?)t.Attribute("Text") == "{DynamicResource Header_Profile}"));
    }

    [Fact]
    public void Sidebar_has_nine_icon_radio_buttons_with_original_commands_order_and_license_entry()
    {
        var root = MainWindowXaml().Root!;
        var sidebar = root.Descendants(Wpf + "Border").Single(border => (string?)border.Attribute("Background") == "{DynamicResource GlassSidebarBrush}");
        Assert.Contains(sidebar.Descendants(Wpf + "Image"), image => (string?)image.Attribute("Source") == "/Resources/app.png");

        var nav = sidebar.Descendants(Wpf + "RadioButton").Where(button => (string?)button.Attribute("Style") == "{StaticResource NavButton}").ToList();
        var expected = new (string Name, string Content, string Command, bool DisabledByTesting, string GlyphCode)[]
        {
            ("NavSpeedTest", "Nav_SpeedTest", "ClosePageCommand", false, "E945"),
            ("NavHistory", "Nav_History", "OpenHistoryCommand", true, "E81C"),
            ("NavProfiles", "Nav_Profiles", "OpenProfileConfigCommand", true, "E8B7"),
            ("NavSettings", "Nav_Settings", "OpenSettingsCommand", true, "E713"),
            ("NavWebServer", "Nav_WebServer", "OpenWebServerCommand", true, "E774"),
            ("NavMore", "Nav_More", "OpenMoreCommand", true, "E712"),
            ("NavEula", "Nav_Eula", "OpenEulaCommand", true, "E8A5"),
            ("NavLicenses", "Nav_Licenses", "OpenLicensesCommand", true, "E8F1"),
            ("NavAbout", "Nav_About", "OpenAboutCommand", true, "E946"),
        };
        Assert.Equal(expected.Length, nav.Count);
        for (var index = 0; index < expected.Length; index++)
        {
            var item = expected[index];
            var button = nav[index];
            Assert.Equal(item.Name, (string?)button.Attribute(Xaml + "Name"));
            Assert.Equal("MainNav", (string?)button.Attribute("GroupName"));
            Assert.Equal($"{{DynamicResource {item.Content}}}", (string?)button.Attribute("Content"));
            Assert.Equal($"{{Binding {item.Command}}}", (string?)button.Attribute("Command"));
            var tag = Assert.IsType<string>(button.Attribute("Tag")?.Value);
            Assert.Equal(item.GlyphCode, ((int)tag[0]).ToString("X4"));
            if (item.DisabledByTesting)
                Assert.Equal("{Binding IsTesting, Converter={StaticResource BoolInverter}}", (string?)button.Attribute("IsEnabled"));
            else
            {
                Assert.Null(button.Attribute("IsEnabled"));
                Assert.Equal("True", (string?)button.Attribute("IsChecked"));
            }
            Assert.Null(button.Attribute("Click"));
        }
    }

    [Fact]
    public void Idle_dashboard_uses_tidewrench_hero_tiles_adapter_card_recent_card_and_empty_placeholder()
    {
        var source = MainWindowSource();
        var document = MainWindowXaml();
        var root = document.Root!;

        var heroButtons = root.Descendants(Wpf + "Button").Where(b => (string?)b.Attribute("Style") == "{StaticResource HeroTileButtonStyle}").ToList();
        Assert.Equal(3, heroButtons.Count);
        Assert.Equal(new[] { "{Binding StartDownloadTestCommand}", "{Binding StartUploadTestCommand}", "{Binding StartFullTestCommand}" },
            heroButtons.Select(b => (string?)b.Attribute("Command")).ToArray());
        Assert.All(heroButtons, button => Assert.Equal("{Binding IsTesting, Converter={StaticResource BoolInverter}}", (string?)button.Attribute("IsEnabled")));
        Assert.Equal(3, root.Descendants(Ui + "SymbolIcon").Count(icon => (string?)icon.Attribute("Symbol") is "ArrowDownload24" or "ArrowUpload24" or "ArrowSync24"));

        Assert.Contains("ItemsSource=\"{Binding AdapterSelectionItems}\"", source, StringComparison.Ordinal);
        Assert.Contains("Text=\"{DynamicResource Idle_ChooseMode}\"", source, StringComparison.Ordinal);
        Assert.Contains("Text=\"{DynamicResource Adapter_Select}\"", source, StringComparison.Ordinal);
        Assert.Contains("Text=\"{DynamicResource Recent_Result}\"", source, StringComparison.Ordinal);
        Assert.Contains("Command=\"{Binding ExportResultCommand}\"", source, StringComparison.Ordinal);
        Assert.Contains("Text=\"{DynamicResource Recent_Empty_Desc}\"", source, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding HasRecentResult, Converter={StaticResource BoolToVisibility}, FallbackValue=Collapsed}\"", source, StringComparison.Ordinal);
        Assert.Contains("Visibility=\"{Binding HasRecentResult, Converter={StaticResource BoolInverter}, FallbackValue=Visible}\"", source, StringComparison.Ordinal);
        foreach (var binding in new[] { "RecentDownloadMbps", "RecentUploadMbps", "RecentLatencyMs", "RecentPacketLossDisplay" })
            Assert.Contains($"{{Binding {binding}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Test_state_metrics_use_3x2_tidewrench_card_grid_and_preserve_chart_adapter_details_bindings()
    {
        var document = MainWindowXaml();
        var root = document.Root!;

        var primary = ElementsWithName(document, "PrimaryMetricsPanel").Single();
        Assert.Equal(Wpf + "Grid", primary.Name);
        Assert.Equal(new[] { "*", "12", "*", "12", "*" }, primary.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition").Select(c => (string?)c.Attribute("Width")).ToArray());
        Assert.Equal(3, primary.Elements(Wpf + "Border").Count());
        foreach (var name in new[] { "MetricDownload", "MetricUpload", "MetricTotal" })
            Assert.Single(ElementsWithName(document, name));

        var secondary = ElementsWithName(document, "SecondaryMetricsPanel").Single();
        Assert.Equal(Wpf + "Grid", secondary.Name);
        Assert.Equal(new[] { "*", "12", "*", "12", "*" }, secondary.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition").Select(c => (string?)c.Attribute("Width")).ToArray());
        Assert.Equal(3, secondary.Element(Wpf + "Grid.RowDefinitions")!.Elements(Wpf + "RowDefinition").Count());
        Assert.Equal(6, secondary.Elements(Wpf + "Border").Count());
        foreach (var name in new[] { "MetricDuration", "MetricLan", "MetricJitter", "MetricWan", "MetricPacketLoss", "MetricTraffic" })
            Assert.Single(ElementsWithName(document, name));

        foreach (var binding in new[]
                 {
                     "DownloadMbps", "UploadMbps", "TotalRateMbps", "ElapsedSeconds", "LatencyMs", "WanLatencyMs",
                     "PacketLossDisplay", "PacketLossDetail", "TotalBytes", "DownloadChartSeries", "UploadChartSeries",
                     "ChartAdapterOptions", "SelectedChartAdapter", "ActiveThreadCount", "AllAdapterRates"
                 })
        {
            Assert.Contains($"{{Binding {binding}", MainWindowSource(), StringComparison.Ordinal);
        }

        var chartGrid = ElementsWithName(document, "ChartGrid").Single();
        Assert.Equal(new[] { "*", "10", "*" }, chartGrid.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition").Select(c => (string?)c.Attribute("Width")).ToArray());
        Assert.Equal("300", (string?)chartGrid.Attribute("MinHeight"));
        Assert.Single(ElementsWithName(document, "DlCol"));
        Assert.Single(ElementsWithName(document, "UlCol"));
        Assert.Equal(2, chartGrid.Descendants(Wpf + "Border").Count(b => (string?)b.Attribute("Style") == "{StaticResource GlassChartCardStyle}"));

        Assert.Equal(2, chartGrid.Descendants().Count(e => e.Name.LocalName == "CartesianChart"));
        Assert.Single(ElementsWithName(document, "AdapterScrollViewer"));
        Assert.Contains(root.Descendants(Wpf + "Expander"), expander => (string?)expander.Attribute("Header") == "{DynamicResource Nic_Details}");
        Assert.Single(ElementsWithName(document, "JitterText"));
        Assert.Contains(root.Descendants(Wpf + "Button"), b => (string?)b.Attribute("Command") == "{Binding CancelTestCommand}" && (string?)b.Attribute("Style") == "{StaticResource DangerButtonStyle}");
    }

    [Fact]
    public void Open_source_license_page_is_wired_localized_and_keeps_required_mit_notices()
    {
        var vmSource = ReadmeAssertions.ReadSourceFile(Path.Combine("ViewModels", "MainViewModel.cs"));
        Assert.Contains("private void OpenLicenses()", vmSource, StringComparison.Ordinal);
        Assert.Contains("CurrentPage = new Views.OpenSourceLicensesPage();", vmSource, StringComparison.Ordinal);

        var pagePath = Path.Combine("Views", "OpenSourceLicensesPage.xaml");
        var page = XDocument.Parse(ReadmeAssertions.ReadSourceFile(pagePath));
        Assert.Equal("NetSpeedTest.Views.OpenSourceLicensesPage", (string?)page.Root!.Attribute(Xaml + "Class"));
        var content = page.ToString();
        Assert.Contains("Tidewrench", content);
        Assert.Contains("Copyright (c) 2026 OlegChe77", content);
        Assert.Contains("MIT License", content);
        foreach (var dependency in new[] { "WPF UI", "LiveCharts2", "CommunityToolkit.Mvvm", "Microsoft.Data.Sqlite", "SQLitePCLRaw", "SkiaSharp" })
            Assert.Contains(dependency, content);

        foreach (var language in new[] { "zh-CN", "en-US" })
        {
            var strings = ReadmeAssertions.ReadSourceFile(Path.Combine("Languages", $"Strings.{language}.xaml"));
            foreach (var key in new[] { "Nav_Licenses", "Licenses_Title", "Licenses_Desc", "Licenses_Reused", "Recent_Empty_Desc" })
                Assert.Contains($"x:Key=\"{key}\"", strings, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Initial_window_bounds_use_1180x800_and_shrink_only_when_work_area_is_smaller()
    {
        var normal = MainWindow.CalculateInitialBounds(new Rect(0, 0, 1920, 1040), 1180, 800, 1000, 640);
        Assert.Equal(1180, normal.Width, 3);
        Assert.Equal(800, normal.Height, 3);
        Assert.Equal((1920 - 1180) / 2.0, normal.Left, 3);
        Assert.Equal((1040 - 800) / 2.0, normal.Top, 3);

        var laptop = MainWindow.CalculateInitialBounds(new Rect(0, 0, 1366, 728), 1180, 800, 1000, 640);
        Assert.Equal(1180, laptop.Width, 3);
        Assert.True(laptop.Height <= 728 && laptop.Height >= 640, $"小工作区高度应收缩到可用范围，实际 {laptop.Height}");
        Assert.True(laptop.Top >= 0 && laptop.Top + laptop.Height <= 728.05, "窗口应完整位于工作区内");
        Assert.True(Math.Abs(laptop.Left - (1366 - laptop.Width) / 2) < 0.05);

        var tiny = MainWindow.CalculateInitialBounds(new Rect(0, 0, 900, 600), 1180, 800, 1000, 640);
        Assert.Equal(1000, tiny.Width, 3);
        Assert.Equal(640, tiny.Height, 3);
    }
}
