using System.IO;
using System.Xml.Linq;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// 只检查运行时不便触发的契约（例如全局快捷键、托盘和服务绑定）。按钮是否可点、页面切换、
/// 对比度和布局交由 ThemeIntegrationTests 加载真实控件验证，不锁定无关的 XAML 层数、间距或元素总数。
/// </summary>
public class MainWindowUiStructureTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Ui = "http://schemas.lepo.co/wpfui/2022/xaml";
    private static readonly XNamespace Helpers = "clr-namespace:NetSpeedTest.Helpers";
    private static readonly XNamespace Lvc = "clr-namespace:LiveChartsCore.SkiaSharpView.WPF;assembly=LiveChartsCore.SkiaSharpView.WPF";

    private static XElement ViewRoot(string view) => XDocument.Parse(
        ReadmeAssertions.ReadSourceFile(Path.Combine("Views", view + ".xaml"))).Root!;

    private static XElement MainWindowRoot() => ViewRoot("MainWindow");

    private static XElement Named(XElement root, string name) =>
        Assert.Single(root.Descendants(), e => (string?)e.Attribute(Xaml + "Name") == name);

    private static bool Binds(XElement element, string property, string path)
    {
        var markup = (string?)element.Attribute(property);
        return markup == $"{{Binding {path}}}" || markup?.StartsWith($"{{Binding {path},", StringComparison.Ordinal) == true;
    }

    [Fact]
    public void Official_title_bar_does_not_swallow_page_controls_or_bypass_close_to_tray()
    {
        var root = MainWindowRoot();
        Assert.Equal(Ui + "FluentWindow", root.Name);
        Assert.Equal("NetSpeedTest.Views.MainWindow", (string?)root.Attribute(Xaml + "Class"));
        Assert.Equal("CanResize", (string?)root.Attribute("ResizeMode"));
        Assert.Equal("True", (string?)root.Attribute("ExtendsContentIntoTitleBar"));
        Assert.Null(root.Attribute("WindowStyle"));
        Assert.DoesNotContain(root.Descendants(), e => e.Name.LocalName.Contains("WindowChrome", StringComparison.Ordinal));
        var bar = Assert.Single(root.Descendants(Ui + "TitleBar"));
        Assert.NotEqual("True", (string?)bar.Attribute("ForceShutdown"));
        Assert.DoesNotContain(bar.Descendants(), e => e.Name.LocalName is "Button" or "ComboBox" or "ListBox");
    }

    [Fact]
    public void Enter_is_reserved_for_the_home_default_button_and_explicit_shortcuts_keep_their_modes()
    {
        var root = MainWindowRoot();
        var shortcuts = root.Element(Ui + "FluentWindow.InputBindings")!.Elements(Wpf + "KeyBinding").ToArray();
        Assert.DoesNotContain(shortcuts, key => (string?)key.Attribute("Key") is "Enter" or "Return");
        foreach (var (key, modifier, command) in new (string, string?, string)[]
                 {
                     ("Escape", null, "CancelTestCommand"), ("D", "Ctrl", "StartDownloadTestCommand"),
                     ("U", "Ctrl", "StartUploadTestCommand"), ("B", "Ctrl", "StartFullTestCommand")
                 })
        {
            var shortcut = Assert.Single(shortcuts, e => (string?)e.Attribute("Key") == key && (string?)e.Attribute("Modifiers") == modifier);
            Assert.True(Binds(shortcut, "Command", command), $"{modifier} {key} 应绑定 {command}");
        }
    }

    [Fact]
    public void All_navigation_destinations_have_a_symbol_a_localized_label_and_a_live_command()
    {
        var root = MainWindowRoot();
        var buttons = root.Descendants(Ui + "Button").Where(b => (string?)b.Attribute("Style") == "{StaticResource NstSidebarButtonStyle}").ToList();
        var destinations = new[]
        {
            ("Nav_SpeedTest", "ClosePageCommand"), ("Nav_History", "OpenHistoryCommand"),
            ("Nav_Profiles", "OpenProfileConfigCommand"), ("Nav_Settings", "OpenSettingsCommand"),
            ("Nav_WebServer", "OpenWebServerCommand"), ("Nav_More", "OpenMoreCommand"),
            ("Nav_Eula", "OpenEulaCommand"), ("Nav_Licenses", "OpenLicensesCommand"), ("Nav_About", "OpenAboutCommand")
        };
        Assert.Equal(destinations.Length, buttons.Count);
        foreach (var (key, command) in destinations)
        {
            var button = Assert.Single(buttons, element => Binds(element, "Command", command));
            Assert.True(Binds(button, "Tag", "CurrentPage"), $"{key} 高亮应跟随当前页");
            Assert.Contains(button.Descendants(Ui + "SymbolIcon"), icon => icon.Attribute("Symbol") != null);
            Assert.Contains(button.Descendants(Wpf + "TextBlock"), label => (string?)label.Attribute("Text") == $"{{DynamicResource {key}}}");
        }
        var host = Assert.Single(root.Descendants(), c => Binds(c, "Content", "CurrentPage"));
        Assert.Equal(Helpers + "AnimatedContentControl", host.Name);
    }

    [Fact]
    public void Page_changes_and_both_navigation_toggle_states_use_the_shared_motion_policy()
    {
        var toggle = Named(MainWindowRoot(), "CompactNavigation");
        var handler = (string?)toggle.Attribute("Checked");
        Assert.False(string.IsNullOrWhiteSpace(handler));
        Assert.Equal(handler, (string?)toggle.Attribute("Unchecked"));
        var shell = ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "MainWindow.xaml.cs"));
        Assert.Contains("InteractionMotion.AnimateWidth(NavigationPane,", shell);

        // 内存宿主没有 PresentationSource，不能触发仅在可见时播放的动画；这里只检查入口和系统开关。
        var host = ReadmeAssertions.ReadSourceFile(Path.Combine("Helpers", "AnimatedContentControl.cs"));
        Assert.Contains("OnContentChanged(", host);
        Assert.Contains("InteractionMotion.FadeSlideIn(", host);
        var motion = ReadmeAssertions.ReadSourceFile(Path.Combine("Helpers", "InteractionMotion.cs"));
        Assert.Contains("SystemParameters.ClientAreaAnimation", motion);
        Assert.Contains("FillBehavior.Stop", motion);
        Assert.DoesNotContain("FillBehavior.HoldEnd", motion);
    }

    [Theory]
    [InlineData("HomeView", "SelectedValue", "SelectedMode")]
    [InlineData("SettingsWindow", "SelectedIndex", "SelectedCategoryIndex")]
    [InlineData("MoreWindow", "SelectedIndex", "SelectedTab")]
    public void Selection_changes_trigger_the_content_transition_also_for_keyboard_navigation(
        string view, string property, string path)
    {
        var selector = Assert.Single(ViewRoot(view).Descendants(), e => Binds(e, property, path));
        Assert.False(string.IsNullOrWhiteSpace((string?)selector.Attribute("SelectionChanged")));
        var code = ReadmeAssertions.ReadSourceFile(Path.Combine("Views", view + ".xaml.cs"));
        Assert.Contains("InteractionMotion.FadeSlideIn(", code);
    }

    [Fact]
    public void Home_groups_mode_profile_and_multi_adapter_selection_with_a_single_start_action()
    {
        Assert.Equal("HomeView", Named(MainWindowRoot(), "LaunchView").Name.LocalName);
        var root = ViewRoot("HomeView");
        var home = Named(root, "HomePanel");
        var mode = Named(home, "ModeSelector");
        Assert.True(Binds(mode, "SelectedValue", "SelectedMode"));
        Assert.Equal("Tag", (string?)mode.Attribute("SelectedValuePath"));
        var launch = Assert.Single(root.Descendants(Ui + "Button"), b => Binds(b, "Command", "StartSelectedTestCommand"));
        Assert.Same(Named(home, "StartButton"), launch);
        Assert.Equal("{StaticResource NstHeroButtonStyle}", (string?)launch.Attribute("Style"));
        Assert.DoesNotContain(home.Descendants(), e => e.Name.LocalName == "Button" &&
            (Binds(e, "Command", "StartDownloadTestCommand") || Binds(e, "Command", "StartUploadTestCommand") || Binds(e, "Command", "StartFullTestCommand")));
        var profile = Assert.Single(root.Descendants(Wpf + "ComboBox"), combo => Binds(combo, "ItemsSource", "Profiles"));
        Assert.Contains(home, profile.Ancestors());
        Assert.True(Binds(profile, "SelectedItem", "SelectedProfile"));
        var adapters = Named(home, "AdapterList");
        Assert.True(Binds(adapters, "ItemsSource", "AdapterSelectionItems"));
        Assert.Contains(adapters.Descendants(Wpf + "CheckBox"), box => Binds(box, "IsChecked", "IsSelected"));
        Assert.Contains(root.Descendants(), label => Binds(label, "Text", "StatusText"));
    }

    [Fact]
    public void Recent_result_has_one_real_source_and_keeps_export_and_nullable_rates()
    {
        var root = ViewRoot("HomeView");
        var results = Named(Named(root, "HomePanel"), "RecentResults");
        Assert.Same(results, Assert.Single(root.Descendants(), e => Binds(e, "Visibility", "HasRecentResult")));
        foreach (var value in new[] { "RecentDownloadMbps", "RecentUploadMbps", "RecentLatencyMs", "RecentPacketLossDisplay" })
            Assert.Contains(results.Descendants(), e => Binds(e, "Text", value));
        Assert.Contains(results.Descendants(), e => Binds(e, "Command", "ExportResultCommand"));
        Assert.DoesNotContain(root.Descendants(), e => (string?)e.Attribute("Text") == "{DynamicResource Recent_Empty}");
    }

    [Fact]
    public void A_single_adapter_selector_controls_both_live_charts_and_keeps_the_splitter()
    {
        Assert.Equal("LiveTestView", Named(MainWindowRoot(), "LiveView").Name.LocalName);
        var root = ViewRoot("LiveTestView");
        var selector = Assert.Single(root.Descendants(Wpf + "ComboBox"), c => Binds(c, "ItemsSource", "ChartAdapterOptions"));
        Assert.True(Binds(selector, "SelectedItem", "SelectedChartAdapter"));
        var chartGrid = Named(root, "ChartGrid");
        var columns = chartGrid.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition").ToList();
        Assert.Same(Named(chartGrid, "DlCol"), columns.First());
        Assert.Same(Named(chartGrid, "UlCol"), columns.Last());
        Assert.Single(chartGrid.Descendants(Wpf + "GridSplitter"));
        var charts = chartGrid.Descendants(Lvc + "CartesianChart").ToList();
        Assert.Equal(2, charts.Count);
        foreach (var series in new[] { "DownloadChartSeries", "UploadChartSeries" })
        {
            var chart = Assert.Single(charts, e => Binds(e, "Series", series));
            Assert.True(Binds(chart, "XAxes", "XAxes"));
            Assert.True(Binds(chart, "YAxes", "YAxes"));
            Assert.Equal("Top", (string?)chart.Attribute("TooltipPosition"));
        }
    }

    [Fact]
    public void Running_state_keeps_adapter_rates_details_and_the_existing_cancel_command()
    {
        var root = ViewRoot("LiveTestView");
        var scroller = Named(root, "AdapterScrollViewer");
        Assert.Equal("OnHorizontalMouseWheel", (string?)scroller.Attribute("PreviewMouseWheel"));
        Assert.Contains(scroller.Descendants(), e => Binds(e, "ItemsSource", "AllAdapterRates"));
        var details = Assert.Single(root.Descendants(Wpf + "Expander"), e => e.Descendants().Any(child => Binds(child, "ItemsSource", "Adapters")));
        Assert.False(string.IsNullOrWhiteSpace((string?)details.Attribute("Expanded")));
        Assert.False(string.IsNullOrWhiteSpace((string?)details.Attribute("Collapsed")));
        foreach (var field in new[] { "IPAddress", "Gateway", "SubnetMask", "MacAddress", "IPv6Address", "DnsServers", "DhcpServer", "Mtu", "StatusText" })
            Assert.Contains(details.Descendants(), label => Binds(label, "Text", field));
        Assert.True(Binds(Named(root, "CancelButton"), "Command", "CancelTestCommand"));
    }

    [Fact]
    public void Tray_commands_and_close_residency_are_not_lost_with_the_new_shell()
    {
        var code = ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "MainWindow.xaml.cs"));
        Assert.DoesNotContain("WindowHelper.ApplyWindowChrome", code);
        foreach (var action in new[] { "TrayIcon.Init(", "TrayIcon.RebuildMenu(", "TrayIcon.ShowBalloon(", "OnClosing(", "Hide();", "Application.Current.Shutdown()" })
            Assert.Contains(action, code);
        foreach (var mode in new[] { "Download", "Upload", "Full" })
            Assert.Contains($"InvokeTestCommand(TestMode.{mode})", code);
        Assert.Contains("cancel: InvokeCancelCommand", code);
        Assert.Contains("exit: ForceClose", code);
        Assert.Contains("LiveView.SetChartFocus(mode)", code);
        var live = ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "LiveTestView.xaml.cs"));
        Assert.Contains("DlCol.BeginAnimation", live);
        Assert.Contains("UlCol.BeginAnimation", live);
        Assert.Contains("FillBehavior.Stop", live);
    }
}
