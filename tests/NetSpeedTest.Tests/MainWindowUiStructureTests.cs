using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// UI-2 主窗口 WPF UI 试点的结构/绑定守卫。只读源文件，不创建 Application、不启动真实窗口、不访问数据库或用户目录。
/// 运行时资源加载（WPF UI 官方字典 + NST Styles.xaml + 品牌色）由 ThemeIntegrationTests 的独立 STA 用例覆盖。
/// </summary>
public class MainWindowUiStructureTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Ui = "http://schemas.lepo.co/wpfui/2022/xaml";
    private static readonly XNamespace Lvc = "clr-namespace:LiveChartsCore.SkiaSharpView.WPF;assembly=LiveChartsCore.SkiaSharpView.WPF";

    private const string SidebarStyleRef = "{StaticResource NstSidebarButtonStyle}";
    private const string HeroStyleRef = "{StaticResource NstHeroButtonStyle}";
    private const string BoolInverterRef = "{Binding IsTesting, Converter={StaticResource BoolInverter}}";
    private const string ButtonTextForegroundBinding = "{Binding Foreground, RelativeSource={RelativeSource AncestorType={x:Type ui:Button}}}";

    private static string MainWindowSource() => ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "MainWindow.xaml"));

    private static XDocument MainWindowXaml() => XDocument.Parse(MainWindowSource());

    private static XDocument StylesXaml() => XDocument.Parse(ReadmeAssertions.ReadSourceFile(Path.Combine("Resources", "Styles.xaml")));

    private static XDocument ThemeXaml(string fileName) => XDocument.Parse(ReadmeAssertions.ReadSourceFile(Path.Combine("Themes", fileName)));

    [Fact]
    public void Root_is_ui_FluentWindow_with_official_titlebar_and_no_legacy_chrome()
    {
        var source = MainWindowSource();
        var document = MainWindowXaml();
        var root = document.Root!;

        Assert.Equal(Ui + "FluentWindow", root.Name);
        Assert.Equal("NetSpeedTest.Views.MainWindow", (string?)root.Attribute(Xaml + "Class"));
        Assert.Equal("NetSpeedTest", (string?)root.Attribute("Title"));
        Assert.Equal("/Resources/app.png", (string?)root.Attribute("Icon"));
        Assert.Equal("720", (string?)root.Attribute("Height"));
        Assert.Equal("1280", (string?)root.Attribute("Width"));
        Assert.Equal("563", (string?)root.Attribute("MinHeight"));
        Assert.Equal("1000", (string?)root.Attribute("MinWidth"));
        Assert.Equal("CenterScreen", (string?)root.Attribute("WindowStartupLocation"));
        Assert.Equal("CanResize", (string?)root.Attribute("ResizeMode"));
        Assert.Equal("{DynamicResource BackgroundBrush}", (string?)root.Attribute("Background"));

        // 试点固定：内容延伸到标题栏 + 无 backdrop 的实色窗口（不做 Mica/透明）。
        Assert.Equal("True", (string?)root.Attribute("ExtendsContentIntoTitleBar"));
        Assert.Equal("None", (string?)root.Attribute("WindowBackdropType"));

        // 旧 chrome 必须彻底消失，不保留第二套。
        Assert.Null(root.Attribute("WindowStyle"));
        Assert.DoesNotContain("WindowStyle=\"None\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("xmlns:shell", source, StringComparison.Ordinal);
        Assert.DoesNotContain("shell:WindowChrome", source, StringComparison.Ordinal);
        Assert.DoesNotContain("WindowChrome", source, StringComparison.Ordinal);
        Assert.DoesNotContain("MinimizeBtn_Click", source, StringComparison.Ordinal);
        Assert.DoesNotContain("MaximizeBtn_Click", source, StringComparison.Ordinal);
        Assert.DoesNotContain("CloseBtn_Click", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Click=", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"─\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"□\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Content=\"✕\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain(root.Descendants(), element =>
            element.Name.LocalName.Contains("WindowChrome", StringComparison.OrdinalIgnoreCase)
            || element.Name.NamespaceName.Contains("System.Windows.Shell", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(root.Descendants(), element =>
            element.Name == Ui + "NavigationView" || element.Name.LocalName.Contains("NavigationView", StringComparison.Ordinal));
        Assert.DoesNotContain("Style=\"{StaticResource SidebarItemStyle}\"", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Style=\"{StaticResource HeroButtonStyle}\"", source, StringComparison.Ordinal);

        // 外层两行 Auto/*；标题栏只放标题与官方三键，不承载任何交互内容。
        var layout = Assert.IsType<XElement>(root.Element(Wpf + "Grid"));
        var rows = layout.Element(Wpf + "Grid.RowDefinitions")!.Elements(Wpf + "RowDefinition")
            .Select(row => (string?)row.Attribute("Height")).ToArray();
        Assert.Equal(new[] { "Auto", "*" }, rows);
        var columns = layout.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition")
            .Select(column => (string?)column.Attribute("Width")).ToArray();
        Assert.Equal(new[] { "190", "*" }, columns);

        var titleBar = Assert.Single(root.Descendants(Ui + "TitleBar"));
        Assert.Equal("AppTitleBar", (string?)titleBar.Attribute(Xaml + "Name"));
        Assert.Equal("NetSpeedTest", (string?)titleBar.Attribute("Title"));
        Assert.Equal("0", (string?)titleBar.Attribute("Grid.Row"));
        Assert.Equal("2", (string?)titleBar.Attribute("Grid.ColumnSpan"));
        Assert.Null(titleBar.Attribute("ForceShutdown")); // 默认 false：关闭键走 Window.Close() → OnClosing 隐藏驻留。
        Assert.Empty(titleBar.Elements());
        Assert.Empty(titleBar.Descendants());
        Assert.True(titleBar.Parent == layout, "ui:TitleBar 应直接位于根 Grid 的 Row 0 并横跨两列。");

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
    public void Official_titlebar_is_alone_while_profile_and_status_move_to_native_tool_row()
    {
        var root = MainWindowXaml().Root!;
        var layout = root.Element(Wpf + "Grid")!;
        var titleBar = Assert.Single(root.Descendants(Ui + "TitleBar"));

        // 标题栏内不得有 ComboBox/Button/TextBlock 等承载内容的子元素；原品牌文字也不再出现在侧栏。
        Assert.Empty(titleBar.Elements());
        Assert.DoesNotContain(root.Descendants(Wpf + "TextBlock"), text => (string?)text.Attribute("Text") == "NetSpeedTest");

        var right = layout.Elements(Wpf + "Grid").Single(grid => (string?)grid.Attribute("Grid.Column") == "1");
        var rightRows = right.Element(Wpf + "Grid.RowDefinitions")!.Elements(Wpf + "RowDefinition")
            .Select(row => (string?)row.Attribute("Height")).ToArray();
        Assert.Equal(new[] { "Auto", "*" }, rightRows);

        var toolRow = right.Elements(Wpf + "Grid").Single(grid => (string?)grid.Attribute("Grid.Row") == "0");
        Assert.Null(toolRow.Attribute("Grid.Column"));
        Assert.Equal("30", (string?)toolRow.Attribute("MinHeight"));
        var toolColumns = toolRow.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition")
            .Select(column => (string?)column.Attribute("Width")).ToArray();
        Assert.Equal(new[] { "Auto", "Auto", "*" }, toolColumns);

        // 原生 WPF ComboBox（不是 ui:ComboBox）且没有本地 Style 覆盖，继续命中最后合并的 NST 模板。
        var combo = Assert.Single(toolRow.Elements(Wpf + "ComboBox"));
        Assert.Equal("1", (string?)combo.Attribute("Grid.Column"));
        Assert.Equal("140", (string?)combo.Attribute("Width"));
        Assert.Equal("{Binding Profiles}", (string?)combo.Attribute("ItemsSource"));
        Assert.Equal("{Binding SelectedProfile}", (string?)combo.Attribute("SelectedItem"));
        Assert.Null(combo.Attribute("Style"));
        Assert.Null(combo.Attribute("Template"));
        var itemTemplate = combo.Element(Wpf + "ComboBox.ItemTemplate")!.Element(Wpf + "DataTemplate")!;
        var itemText = Assert.Single(itemTemplate.Descendants(Wpf + "TextBlock"));
        Assert.Equal("{Binding Name}", (string?)itemText.Attribute("Text"));
        Assert.Equal("CharacterEllipsis", (string?)itemText.Attribute("TextTrimming"));

        var label = toolRow.Elements(Wpf + "TextBlock").Single(text => (string?)text.Attribute("Text") == "{DynamicResource Header_Profile}");
        Assert.Equal("0", (string?)label.Attribute("Grid.Column"));
        Assert.Equal("{DynamicResource TextSecondaryBrush}", (string?)label.Attribute("Foreground"));

        var status = toolRow.Elements(Wpf + "TextBlock").Single(text => (string?)text.Attribute("Text") == "{Binding StatusText}");
        Assert.Equal("2", (string?)status.Attribute("Grid.Column"));
        Assert.Equal("{DynamicResource TextSecondaryBrush}", (string?)status.Attribute("Foreground"));
        Assert.Equal("CharacterEllipsis", (string?)status.Attribute("TextTrimming"));

        // 标题栏不属于右侧工具行；三个受控元素都是原生 NST 的 WPF 类型。
        Assert.NotEqual(titleBar, toolRow);
        Assert.Equal(Wpf + "ComboBox", combo.Name);
        Assert.Equal(Wpf + "TextBlock", label.Name);
        Assert.Equal(Wpf + "TextBlock", status.Name);
        Assert.Empty(root.Descendants(Ui + "ComboBox"));
    }

    [Fact]
    public void Sidebar_has_eight_ui_buttons_with_original_commands_order_disabled_rule_and_symbol_icons()
    {
        var root = MainWindowXaml().Root!;
        var allUiButtons = root.Descendants(Ui + "Button").ToList();
        Assert.Equal(12, allUiButtons.Count); // 9 个侧栏（含开源许可）+ 3 个 Hero，无其他 ui:Button 混入。

        var sidebarButtons = allUiButtons.Where(button => (string?)button.Attribute("Style") == SidebarStyleRef).ToList();
        Assert.Equal(9, sidebarButtons.Count);

        var expected = new (string Content, string Command, string? DisabledRule, string? Margin, string Icon)[]
        {
            (Content: "Nav_SpeedTest", Command: "ClosePageCommand", DisabledRule: (string?)null, Margin: (string?)null, Icon: "TopSpeed24"),
            ("Nav_History", "OpenHistoryCommand", BoolInverterRef, "0,4,0,0", "History24"),
            ("Nav_Profiles", "OpenProfileConfigCommand", BoolInverterRef, "0,4,0,0", "Folder24"),
            ("Nav_Settings", "OpenSettingsCommand", BoolInverterRef, "0,4,0,0", "Settings24"),
            ("Nav_WebServer", "OpenWebServerCommand", BoolInverterRef, "0,4,0,0", "Server24"),
            ("Nav_More", "OpenMoreCommand", BoolInverterRef, "0,4,0,0", "MoreHorizontal24"),
            ("Nav_Eula", "OpenEulaCommand", BoolInverterRef, (string?)null, "DocumentText24"),
            ("Nav_Licenses", "OpenLicensesCommand", BoolInverterRef, "0,4,0,0", "DocumentBulletList24"),
            ("Nav_About", "OpenAboutCommand", BoolInverterRef, "0,4,0,0", "Info24"),
        };

        for (var index = 0; index < expected.Length; index++)
        {
            var item = expected[index];
            var button = sidebarButtons[index];

            Assert.Equal(Ui + "Button", button.Name);
            AssertExplicitButtonText(button, item.Content);
            Assert.Equal($"{{Binding {item.Command}}}", (string?)button.Attribute("Command"));
            Assert.Equal(item.DisabledRule, (string?)button.Attribute("IsEnabled"));
            Assert.Equal(item.Margin, (string?)button.Attribute("Margin"));
            Assert.Null(button.Attribute("Click"));

            var iconHost = button.Element(Ui + "Button.Icon");
            Assert.True(iconHost is not null, $"侧栏 {item.Content} 缺少 ui:Button.Icon");
            var symbol = Assert.Single(iconHost!.Elements(Ui + "SymbolIcon"));
            Assert.Equal(item.Icon, (string?)symbol.Attribute("Symbol"));
            Assert.Null(symbol.Attribute("Filled")); // 默认 Regular 字形。

            if (index == 0)
            {
                // 速度测试项保持蓝色强调 + SemiBold 的选中观感。
                Assert.Equal("{DynamicResource AccentBrush}", (string?)button.Attribute("Foreground"));
                Assert.Equal("SemiBold", (string?)button.Attribute("FontWeight"));
            }
            else
            {
                // 其余项不写局部覆盖，统一继承 NstSidebarButtonStyle 的 TextPrimaryBrush / Normal。
                Assert.Null(button.Attribute("Foreground"));
                Assert.Null(button.Attribute("FontWeight"));
            }
        }

        // 唯一带 ToolTip 的 Web 服务项仍保留原资源键。
        var webServer = sidebarButtons[4];
        Assert.Equal("{DynamicResource Nav_WebServer}", (string?)webServer.Attribute("ToolTip"));

        // 图标名称不重复、全部是合法的 SymbolRegular 名称；上面已按原有顺序逐一锁定。
        Assert.Equal(9, sidebarButtons.Select(button => (string?)button.Element(Ui + "Button.Icon")!.Element(Ui + "SymbolIcon")!.Attribute("Symbol")).Distinct().Count());
    }

    [Fact]
    public void Hero_buttons_are_three_ui_buttons_with_original_content_command_enabled_rule_and_margin()
    {
        var root = MainWindowXaml().Root!;
        var heroButtons = root.Descendants(Ui + "Button").Where(button => (string?)button.Attribute("Style") == HeroStyleRef).ToList();
        Assert.Equal(3, heroButtons.Count);

        var expected = new (string Content, string Command, string? Margin)[]
        {
            (Content: "Btn_Download", Command: "StartDownloadTestCommand", Margin: (string?)null),
            (Content: "Btn_Upload", Command: "StartUploadTestCommand", Margin: "16,0,0,0"),
            (Content: "Btn_Both", Command: "StartFullTestCommand", Margin: "16,0,0,0"),
        };

        for (var index = 0; index < expected.Length; index++)
        {
            var item = expected[index];
            var button = heroButtons[index];
            Assert.Equal(Ui + "Button", button.Name);
            AssertExplicitButtonText(button, item.Content);
            Assert.Equal($"{{Binding {item.Command}}}", (string?)button.Attribute("Command"));
            Assert.Equal(BoolInverterRef, (string?)button.Attribute("IsEnabled"));
            Assert.Equal(item.Margin, (string?)button.Attribute("Margin"));
            Assert.Null(button.Attribute("Click"));
            // 尺寸/绿色三态集中在 NstHeroButtonStyle；按钮自身不覆盖颜色，白字由样式 Foreground=White 经显式 TextBlock 绑定到按钮实际 Foreground。
            Assert.Null(button.Attribute("Background"));
            Assert.Null(button.Attribute("Foreground"));
            Assert.Null(button.Attribute("Width"));
            Assert.Null(button.Attribute("Height"));
        }

        // 原始布局：空闲态三个按钮位于居中 StackPanel 的横向 StackPanel 内，图标为可选故未额外添加。
        var heroRow = heroButtons[0].Parent;
        Assert.Equal(Wpf + "StackPanel", heroRow!.Name);
        Assert.Equal("Horizontal", (string?)heroRow.Attribute("Orientation"));
        Assert.All(heroButtons, button => Assert.Same(heroRow, button.Parent));
    }

    [Fact]
    public void Styles_add_only_two_ui_Button_styles_and_leave_all_legacy_NST_styles_in_place()
    {
        var root = StylesXaml().Root!;

        // 旧 NST 字典直接定义的样式保持 24 个（15 隐式 + 9 显式），没有被删除或挪走。
        var legacyStyles = root.Elements(Wpf + "Style").ToList();
        Assert.Equal(24, legacyStyles.Count);
        Assert.Equal(15, legacyStyles.Count(style => style.Attribute(Xaml + "Key") is null));
        var legacyKeys = legacyStyles.Select(style => (string?)style.Attribute(Xaml + "Key")).Where(key => key is not null).ToHashSet();
        foreach (var key in new[]
                 {
                     "AccentButtonStyle", "DangerButtonStyle", "CardStyle", "CardBorderStyle", "GlassCardStyle", "GlassChartCardStyle",
                     "SidebarItemStyle", "HeroButtonStyle", "DataRowStyle"
                 })
        {
            Assert.Contains(key, legacyKeys);
        }
        // 旧侧栏/主测速样式仍是原生 Button 类型，供未迁移窗口与回退保留。
        Assert.Equal("Button", (string?)legacyStyles.Single(style => (string?)style.Attribute(Xaml + "Key") == "SidebarItemStyle").Attribute("TargetType"));
        Assert.Equal("Button", (string?)legacyStyles.Single(style => (string?)style.Attribute(Xaml + "Key") == "HeroButtonStyle").Attribute("TargetType"));

        // 本轮新增只放在一个独立的内嵌合并字典里，且只包含两个 ui:Button 样式。
        var merged = Assert.IsType<XElement>(root.Element(Wpf + "ResourceDictionary.MergedDictionaries"));
        var newDictionary = Assert.Single(merged.Elements(Wpf + "ResourceDictionary"));
        var newStyles = newDictionary.Elements(Wpf + "Style").ToList();
        Assert.Equal(2, newStyles.Count);
        Assert.Equal(new[] { "NstSidebarButtonStyle", "NstHeroButtonStyle" }, newStyles.Select(style => (string?)style.Attribute(Xaml + "Key")).ToArray());
        Assert.All(newStyles, style =>
        {
            Assert.Equal("{x:Type ui:Button}", (string?)style.Attribute("TargetType"));
            Assert.Equal("{StaticResource {x:Type ui:Button}}", (string?)style.Attribute("BasedOn"));
        });

        var sidebar = SetterMap(newStyles.Single(style => (string?)style.Attribute(Xaml + "Key") == "NstSidebarButtonStyle"));
        var expectedSidebar = new Dictionary<string, string>
        {
            ["Appearance"] = "Transparent",
            ["Background"] = "Transparent",
            ["Foreground"] = "{DynamicResource TextPrimaryBrush}",
            ["PressedForeground"] = "{DynamicResource TextPrimaryBrush}",
            ["MouseOverBackground"] = "{DynamicResource CardHoverBrush}",
            ["PressedBackground"] = "{DynamicResource BorderBrush}",
            ["BorderBrush"] = "Transparent",
            ["MouseOverBorderBrush"] = "Transparent",
            ["PressedBorderBrush"] = "Transparent",
            ["BorderThickness"] = "0",
            ["Padding"] = "14,11",
            ["FontSize"] = "14",
            ["FontWeight"] = "Normal",
            ["FontFamily"] = "Segoe UI, Microsoft YaHei",
            ["CornerRadius"] = "8",
            ["HorizontalAlignment"] = "Stretch",
            ["HorizontalContentAlignment"] = "Left",
            ["VerticalContentAlignment"] = "Center",
            ["Cursor"] = "Hand",
        };
        AssertEqualSetters(expectedSidebar, sidebar, "NstSidebarButtonStyle");

        var hero = SetterMap(newStyles.Single(style => (string?)style.Attribute(Xaml + "Key") == "NstHeroButtonStyle"));
        var expectedHero = new Dictionary<string, string>
        {
            ["Appearance"] = "Secondary",
            ["Background"] = "{DynamicResource PrimaryActionBrush}",
            ["MouseOverBackground"] = "{DynamicResource PrimaryActionHoverBrush}",
            ["PressedBackground"] = "{DynamicResource PrimaryActionPressedBrush}",
            ["Foreground"] = "White",
            ["PressedForeground"] = "White",
            ["BorderBrush"] = "Transparent",
            ["MouseOverBorderBrush"] = "Transparent",
            ["PressedBorderBrush"] = "Transparent",
            ["BorderThickness"] = "0",
            ["Width"] = "150",
            ["Height"] = "64",
            ["FontSize"] = "16",
            ["FontWeight"] = "SemiBold",
            ["FontFamily"] = "Segoe UI, Microsoft YaHei",
            ["Padding"] = "0",
            ["CornerRadius"] = "8",
            ["HorizontalAlignment"] = "Center",
            ["VerticalAlignment"] = "Center",
            ["HorizontalContentAlignment"] = "Center",
            ["VerticalContentAlignment"] = "Center",
            ["Cursor"] = "Hand",
        };
        AssertEqualSetters(expectedHero, hero, "NstHeroButtonStyle");

        // 绿色主操作不得引用 WPF UI accent / 默认 ButtonBackground；没有走默认 Primary 蓝色方案。
        Assert.DoesNotContain(hero, pair => pair.Value.Contains("Accent", StringComparison.OrdinalIgnoreCase)
            || pair.Value.Contains("ButtonBackground", StringComparison.OrdinalIgnoreCase)
            || pair.Value.Contains("PaletteGreen", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Theme_palettes_add_only_green_primary_action_brushes_and_keep_all_existing_colors()
    {
        var expectedDark = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BackgroundBrush"] = "#1C1C1E",
            ["SurfaceBrush"] = "#252528",
            ["CardBrush"] = "#2C2C30",
            ["CardHoverBrush"] = "#333338",
            ["BorderBrush"] = "#3A3A40",
            ["BorderLightBrush"] = "#2C2C30",
            ["AccentBrush"] = "#4CC2FF",
            ["AccentHoverBrush"] = "#7AD8FF",
            ["TextPrimaryBrush"] = "#F5F5F7",
            ["TextSecondaryBrush"] = "#C7C7CC",
            ["TextMutedBrush"] = "#8E8E93",
            ["SuccessBrush"] = "#34C759",
            ["WarningBrush"] = "#FFD60A",
            ["ErrorBrush"] = "#FF453A",
            ["DownloadChartStroke"] = "#4CC2FF",
            ["UploadChartStroke"] = "#FF7AC3",
            ["GlassFillBrush"] = "#2C2C30",
            ["GlassBorderBrush"] = "#3A3A40",
            ["GlassHighlightBrush"] = "#333338",
            ["GlassSidebarBrush"] = "#252528",
            ["GlassChartBrush"] = "#252528",
            ["PrimaryActionBrush"] = "#238636",
            ["PrimaryActionHoverBrush"] = "#2EA043",
            ["PrimaryActionPressedBrush"] = "#1E7A33",
        };
        var expectedLight = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["BackgroundBrush"] = "#F3F3F7",
            ["SurfaceBrush"] = "#FCFCFE",
            ["CardBrush"] = "#FFFFFF",
            ["CardHoverBrush"] = "#EEEEF2",
            ["BorderBrush"] = "#E3E3E8",
            ["BorderLightBrush"] = "#F0F0F4",
            ["AccentBrush"] = "#0067B8",
            ["AccentHoverBrush"] = "#106EBE",
            ["TextPrimaryBrush"] = "#1A1A1E",
            ["TextSecondaryBrush"] = "#55555C",
            ["TextMutedBrush"] = "#8E8E93",
            ["SuccessBrush"] = "#248A3D",
            ["WarningBrush"] = "#B58900",
            ["ErrorBrush"] = "#D70015",
            ["DownloadChartStroke"] = "#0078D4",
            ["UploadChartStroke"] = "#D63384",
            ["GlassFillBrush"] = "#FFFFFF",
            ["GlassBorderBrush"] = "#E3E3E8",
            ["GlassHighlightBrush"] = "#EEEEF2",
            ["GlassSidebarBrush"] = "#FCFCFE",
            ["GlassChartBrush"] = "#FCFCFE",
            ["PrimaryActionBrush"] = "#1F883D",
            ["PrimaryActionHoverBrush"] = "#166B2E",
            ["PrimaryActionPressedBrush"] = "#145F27",
        };

        var dark = BrushColors("Dark.xaml");
        var light = BrushColors("Light.xaml");
        Assert.Equal(24, dark.Count);
        Assert.Equal(24, light.Count);
        foreach (var (themeName, actual, expected) in new[] { ("Dark.xaml", dark, expectedDark), ("Light.xaml", light, expectedLight) })
        {
            Assert.Equal(expected.Keys.OrderBy(key => key, StringComparer.Ordinal), actual.Keys.OrderBy(key => key, StringComparer.Ordinal));
            foreach (var (key, color) in expected)
            {
                Assert.True(actual.TryGetValue(key, out var actualColor), $"{themeName} 缺少画刷 {key}");
                Assert.True(string.Equals(color, actualColor, StringComparison.OrdinalIgnoreCase),
                    $"{themeName} 的 {key} 应为 {color}，实际 {actualColor}");
            }
        }
    }

    [Fact]
    public void Idle_adapter_and_recent_result_use_ui_Card_with_NST_surface_semantics_and_preserved_bindings()
    {
        var root = MainWindowXaml().Root!;
        var cards = root.Descendants(Ui + "Card").ToList();
        Assert.Equal(2, cards.Count);

        var adapter = Assert.Single(cards, card => card.Descendants(Wpf + "ItemsControl")
            .Any(items => (string?)items.Attribute("ItemsSource") == "{Binding AdapterSelectionItems}"));
        var recent = Assert.Single(cards, card => card.Descendants(Wpf + "Button")
            .Any(button => (string?)button.Attribute("Command") == "{Binding ExportResultCommand}"));

        // 两张卡片都显式保留原 NST 底色/描边/内边距/外边距，不依赖 WPF UI 默认 CardBackground。
        foreach (var card in new[] { adapter, recent })
        {
            Assert.Equal(Ui + "Card", card.Name);
            Assert.Null(card.Attribute("Style"));
            Assert.Equal("{DynamicResource GlassFillBrush}", (string?)card.Attribute("Background"));
            Assert.Equal("{DynamicResource GlassBorderBrush}", (string?)card.Attribute("BorderBrush"));
            Assert.Equal("1", (string?)card.Attribute("BorderThickness"));
            Assert.Equal("0,16,0,0", (string?)card.Attribute("Margin"));
        }
        Assert.Equal("10,8", (string?)adapter.Attribute("Padding"));
        Assert.Null(adapter.Attribute("Grid.Row"));
        Assert.Equal("14", (string?)recent.Attribute("Padding"));
        Assert.Equal("1", (string?)recent.Attribute("Grid.Row"));
        Assert.Equal("Stretch", (string?)recent.Attribute("HorizontalAlignment"));
        Assert.Equal("Stretch", (string?)recent.Attribute("VerticalAlignment"));
        Assert.Equal("{Binding HasRecentResult, Converter={StaticResource BoolToVisibility}, FallbackValue=Collapsed}", (string?)recent.Attribute("Visibility"));

        // Card 4.3.0 没有公开 CLR CornerRadius；官方模板读取 DynamicResource ControlCornerRadius，故用局部资源保留原 6 / 10。
        Assert.Equal("6", CardCornerRadius(adapter));
        Assert.Equal("10", CardCornerRadius(recent));

        // 网卡选择：原原子控件、模板与绑定保持。
        Assert.Contains(adapter.Descendants(Wpf + "TextBlock"), text => (string?)text.Attribute("Text") == "{DynamicResource Adapter_Select}");
        var selection = Assert.Single(adapter.Descendants(Wpf + "ItemsControl"));
        Assert.Equal("{Binding AdapterSelectionItems}", (string?)selection.Attribute("ItemsSource"));
        var wrapPanel = selection.Element(Wpf + "ItemsControl.ItemsPanel")!.Element(Wpf + "ItemsPanelTemplate")!.Element(Wpf + "WrapPanel");
        Assert.NotNull(wrapPanel);
        var checkBox = Assert.Single(selection.Descendants(Wpf + "CheckBox"));
        Assert.Equal(Wpf + "CheckBox", checkBox.Name);
        Assert.Equal("{Binding IsSelected}", (string?)checkBox.Attribute("IsChecked"));
        Assert.Equal("{DynamicResource TextPrimaryBrush}", (string?)checkBox.Attribute("Foreground"));
        Assert.Equal("0,2,16,2", (string?)checkBox.Attribute("Margin"));
        var adapterItemTexts = checkBox.Descendants(Wpf + "TextBlock").ToList();
        Assert.Contains(adapterItemTexts, text => (string?)text.Attribute("Text") == "{Binding Name}");
        Assert.Contains(adapterItemTexts, text => (string?)text.Attribute("Text") == "{Binding KindText}");
        Assert.Contains(adapterItemTexts, text => (string?)text.Attribute("Text") == "{Binding IPAddress, TargetNullValue='无IP'}");

        // 最近结果：原数据绑定与导出命令保持；导出按钮选择保留原生 NST Button（未迁移，命中 NST 隐式样式）。
        foreach (var expectedRun in new[]
                 {
                     "{Binding RecentDownloadMbps, Mode=OneWay, Converter={StaticResource RateDisplayConverter}}",
                     "{Binding RecentUploadMbps, Mode=OneWay, Converter={StaticResource RateDisplayConverter}}",
                     "{Binding RecentLatencyMs, Mode=OneWay, Converter={StaticResource LatencyDisplayConverter}}",
                 })
        {
            Assert.Contains(recent.Descendants(Wpf + "Run"), run => (string?)run.Attribute("Text") == expectedRun);
        }
        Assert.Equal("{Binding RecentPacketLossDisplay, Mode=OneWay}", (string?)recent.Descendants(Wpf + "TextBlock")
            .Single(text => (string?)text.Attribute("Text") == "{Binding RecentPacketLossDisplay, Mode=OneWay}").Attribute("Text"));
        Assert.Contains(recent.Descendants(Wpf + "TextBlock"), text => (string?)text.Attribute("Text") == "{DynamicResource Recent_Result}");
        Assert.Contains(recent.Descendants(Wpf + "TextBlock"), text => (string?)text.Attribute("Text") == "{DynamicResource Recent_PacketLoss}");
        Assert.Contains(recent.Descendants(Wpf + "TextBlock"), text => (string?)text.Attribute("Foreground") == "{DynamicResource SuccessBrush}"
            && text.Elements(Wpf + "Run").Any(run => (string?)run.Attribute("Text") == "{Binding RecentLatencyMs, Mode=OneWay, Converter={StaticResource LatencyDisplayConverter}}"));

        var export = Assert.Single(recent.Descendants(Wpf + "Button"));
        Assert.Equal(Wpf + "Button", export.Name); // 明确保留原生 NST 按钮，不是 ui:Button。
        Assert.Equal("{DynamicResource Export}", (string?)export.Attribute("Content"));
        Assert.Equal("70", (string?)export.Attribute("Width"));
        Assert.Equal("16,0,0,0", (string?)export.Attribute("Margin"));
        Assert.Equal("Center", (string?)export.Attribute("VerticalAlignment"));
        Assert.Equal("{Binding ExportResultCommand}", (string?)export.Attribute("Command"));
        Assert.Empty(recent.Descendants(Ui + "Button"));
    }

    [Fact]
    public void Test_state_metrics_charts_details_and_named_code_fields_are_preserved()
    {
        var root = MainWindowXaml().Root!;

        var named = root.Descendants().Where(element => element.Attribute(Xaml + "Name") is not null)
            .ToDictionary(element => (string)element.Attribute(Xaml + "Name")!, element => element);
        var expectedNames = new[]
        {
            "AdapterScrollViewer", "AppTitleBar", "ChartGrid", "DlCol", "JitterText",
            "MetricDownload", "MetricDuration", "MetricJitter", "MetricLan", "MetricPacketLoss",
            "MetricTotal", "MetricTraffic", "MetricUpload", "MetricWan",
            "MetricsPanel", "PrimaryMetricsPanel", "SecondaryMetricsPanel", "UlCol"
        }.OrderBy(key => key, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedNames, named.Keys.OrderBy(key => key, StringComparer.Ordinal).ToArray());
        Assert.Equal(Ui + "TitleBar", named["AppTitleBar"].Name);
        Assert.Equal(Wpf + "Grid", named["ChartGrid"].Name);
        Assert.Equal(Wpf + "ColumnDefinition", named["DlCol"].Name);
        Assert.Equal(Wpf + "ColumnDefinition", named["UlCol"].Name);
        Assert.Equal(Wpf + "TextBlock", named["JitterText"].Name);
        Assert.Equal(Wpf + "ScrollViewer", named["AdapterScrollViewer"].Name);
        Assert.Equal(Wpf + "StackPanel", named["MetricsPanel"].Name);
        Assert.Equal(Wpf + "WrapPanel", named["PrimaryMetricsPanel"].Name);
        Assert.Equal(Wpf + "Grid", named["SecondaryMetricsPanel"].Name);
        foreach (var metricName in new[]
                 {
                     "MetricDownload", "MetricUpload", "MetricTotal", "MetricDuration", "MetricLan", "MetricJitter",
                     "MetricWan", "MetricPacketLoss", "MetricTraffic"
                 })
        {
            Assert.Equal(Wpf + "StackPanel", named[metricName].Name);
        }

        var chartGrid = named["ChartGrid"];
        var columns = chartGrid.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition").ToList();
        Assert.Equal(3, columns.Count);
        Assert.Same(named["DlCol"], columns[0]);
        Assert.Equal("*", (string?)columns[0].Attribute("Width"));
        Assert.Null(columns[1].Attribute(Xaml + "Name"));
        Assert.Equal("Auto", (string?)columns[1].Attribute("Width"));
        Assert.Same(named["UlCol"], columns[2]);
        Assert.Equal("*", (string?)columns[2].Attribute("Width"));
        var splitter = Assert.Single(chartGrid.Elements(Wpf + "GridSplitter"));
        Assert.Equal("1", (string?)splitter.Attribute("Grid.Column"));
        Assert.Equal("4", (string?)splitter.Attribute("Width"));
        Assert.Equal("Stretch", (string?)splitter.Attribute("VerticalAlignment"));

        // 双图表仍为原生 NST Border + GlassChartCardStyle，LiveCharts 控件的系列与坐标绑定不变。
        var chartCards = chartGrid.Elements(Wpf + "Border").ToList();
        Assert.Equal(2, chartCards.Count);
        Assert.All(chartCards, border => Assert.Equal("{StaticResource GlassChartCardStyle}", (string?)border.Attribute("Style")));
        Assert.Equal("0", (string?)chartCards[0].Attribute("Grid.Column"));
        Assert.Equal("2", (string?)chartCards[1].Attribute("Grid.Column"));
        var downloadChart = Assert.Single(chartCards[0].Descendants(Lvc + "CartesianChart"));
        var uploadChart = Assert.Single(chartCards[1].Descendants(Lvc + "CartesianChart"));
        Assert.Equal("{Binding DownloadChartSeries}", (string?)downloadChart.Attribute("Series"));
        Assert.Equal("{Binding UploadChartSeries}", (string?)uploadChart.Attribute("Series"));
        foreach (var chart in new[] { downloadChart, uploadChart })
        {
            Assert.Equal("{Binding XAxes}", (string?)chart.Attribute("XAxes"));
            Assert.Equal("{Binding YAxes}", (string?)chart.Attribute("YAxes"));
            Assert.Equal("Top", (string?)chart.Attribute("TooltipPosition"));
        }
        Assert.Equal(2, root.Descendants(Wpf + "ComboBox").Count(combo => (string?)combo.Attribute("ItemsSource") == "{Binding ChartAdapterOptions}"
            && (string?)combo.Attribute("SelectedItem") == "{Binding SelectedChartAdapter}"));
        Assert.Equal(2, chartCards.SelectMany(card => card.Descendants(Wpf + "ComboBox")).Count());

        // 实时指标：JitterText 仍是原生 TextBlock，供 MainViewModel 直接赋值；它属于下层自适应指标容器，
        // 不再处于单行九等分 UniformGrid 中（两层结构与逐项绑定另见下方专门用例）。
        var jitter = named["JitterText"];
        Assert.Equal("--", (string?)jitter.Attribute("Text"));
        Assert.Equal("20", (string?)jitter.Attribute("FontSize"));
        Assert.Equal("{DynamicResource TextPrimaryBrush}", (string?)jitter.Attribute("Foreground"));
        var metrics = named["MetricsPanel"];
        Assert.Same(named["MetricJitter"], jitter.Parent);
        Assert.Equal("2", (string?)named["MetricJitter"].Attribute("Grid.Column"));
        Assert.Contains(metrics, jitter.Ancestors());
        Assert.Empty(jitter.Ancestors(Wpf + "UniformGrid"));
        var metricTextValues = metrics.Descendants().SelectMany(element => element.Attributes("Text"))
            .Select(attribute => attribute.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var binding in new[]
                 {
                     "{Binding DownloadMbps, Converter={StaticResource RateDisplayConverter}}",
                     "{Binding UploadMbps, Converter={StaticResource RateDisplayConverter}}",
                     "{Binding TotalRateMbps, Mode=OneWay, Converter={StaticResource RateDisplayConverter}}",
                     "{Binding ElapsedSeconds, Converter={StaticResource DurationDisplayConverter}}",
                     "{Binding LatencyMs, Converter={StaticResource LatencyDisplayConverter}}",
                     "{Binding WanLatencyMs, Converter={StaticResource LatencyDisplayConverter}}",
                     "{Binding PacketLossDisplay, Mode=OneWay}",
                     "{Binding TotalBytes, Converter={StaticResource BytesDisplayConverter}}",
                 })
        {
            Assert.Contains(binding, metricTextValues);
        }
        Assert.Contains(metrics.Descendants(Wpf + "TextBlock"), text => (string?)text.Attribute("Text") == "{Binding PacketLossDetail}");

        // 网卡实时速率条与折叠详情仍是原生控件和原绑定；横向滚轮事件仍由代码隐藏处理。
        var adapterScroller = named["AdapterScrollViewer"];
        Assert.Equal("0,8,0,0", (string?)adapterScroller.Attribute("Margin"));
        Assert.Equal("Auto", (string?)adapterScroller.Attribute("HorizontalScrollBarVisibility"));
        Assert.Equal("Disabled", (string?)adapterScroller.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("OnHorizontalMouseWheel", (string?)adapterScroller.Attribute("PreviewMouseWheel"));
        Assert.Contains(adapterScroller.Descendants(Wpf + "ItemsControl"), items => (string?)items.Attribute("ItemsSource") == "{Binding AllAdapterRates}");
        var details = root.Descendants(Wpf + "Expander").Single(expander => (string?)expander.Attribute("Header") == "{DynamicResource Nic_Details}");
        Assert.Contains(details.Descendants(Wpf + "ItemsControl"), items => (string?)items.Attribute("ItemsSource") == "{Binding Adapters}");
        Assert.Contains(root.Descendants(Wpf + "Button"), button => button.Name == Wpf + "Button"
            && (string?)button.Attribute("Style") == "{StaticResource DangerButtonStyle}"
            && (string?)button.Attribute("Command") == "{Binding CancelTestCommand}");

        // 新建 ui:Card 只用于空闲态两处；测速态其余 NST Border（图表、速率条、详情等）未迁移。
        Assert.Equal(2, root.Descendants(Ui + "Card").Count());
        Assert.Contains(root.Descendants(Wpf + "Border"), border => (string?)border.Attribute("Background") == "{DynamicResource SurfaceBrush}"
            && border.Element(Wpf + "TextBlock") is not null);
    }

    [Fact]
    public void Test_state_metrics_use_two_centered_adaptive_tiers_and_preserve_each_metric_contract()
    {
        var root = MainWindowXaml().Root!;
        var named = root.Descendants().Where(element => element.Attribute(Xaml + "Name") is not null)
            .ToDictionary(element => (string)element.Attribute(Xaml + "Name")!, element => element);
        var metrics = named["MetricsPanel"];
        Assert.Equal(Wpf + "StackPanel", metrics.Name);
        Assert.Equal("0", (string?)metrics.Attribute("Grid.Row"));
        Assert.Equal("0,0,0,8", (string?)metrics.Attribute("Margin"));
        Assert.Null(metrics.Attribute("Visibility"));
        var layers = metrics.Elements().ToList();
        Assert.Equal(2, layers.Count);

        // 上层：仅下载/上传/总速率，按内容取宽并居中的 WrapPanel；不再使用九等分 UniformGrid。
        var primary = Assert.IsType<XElement>(layers[0]);
        Assert.Same(named["PrimaryMetricsPanel"], primary);
        Assert.Equal(Wpf + "WrapPanel", primary.Name);
        Assert.Equal("Horizontal", (string?)primary.Attribute("Orientation"));
        Assert.Equal("Center", (string?)primary.Attribute("HorizontalAlignment"));
        Assert.DoesNotContain(root.Descendants(Wpf + "UniformGrid"), grid => grid.Ancestors().Contains(metrics));
        var upper = primary.Elements(Wpf + "StackPanel").ToList();
        Assert.Equal(new[] { "MetricDownload", "MetricUpload", "MetricTotal" }, upper.Select(item => (string?)item.Attribute(Xaml + "Name")).ToArray());
        foreach (var (name, showBinding) in new[]
                 {
                     ("MetricDownload", "ShowDownloadMetrics"),
                     ("MetricUpload", "ShowUploadMetrics"),
                     ("MetricTotal", "ShowTotalMetrics"),
                 })
        {
            var item = named[name];
            Assert.Same(item, Assert.Single(upper, candidate => ReferenceEquals(candidate, item)));
            Assert.Equal(Wpf + "StackPanel", item.Name);
            Assert.Equal("Center", (string?)item.Attribute("HorizontalAlignment"));
            Assert.Equal("14,0,14,2", (string?)item.Attribute("Margin"));
            Assert.Equal($"{{Binding {showBinding}, Converter={{StaticResource BoolToVisibility}}}}", (string?)item.Attribute("Visibility"));
        }

        AssertUpperMetric(named["MetricDownload"], "Metric_Download", "{DynamicResource DownloadChartStroke}", "▼ ",
            "{Binding DownloadMbps, Converter={StaticResource RateDisplayConverter}}");
        AssertUpperMetric(named["MetricUpload"], "Metric_Upload", "{DynamicResource UploadChartStroke}", "▲ ",
            "{Binding UploadMbps, Converter={StaticResource RateDisplayConverter}}");
        AssertUpperMetric(named["MetricTotal"], "Metric_Total", "{DynamicResource SuccessBrush}", "⇅ ",
            "{Binding TotalRateMbps, Mode=OneWay, Converter={StaticResource RateDisplayConverter}}");

        // 下层：时长/内网延迟/抖动/外网延迟/丢包率/总流量，六个等宽星号列各有自己的容器。
        var secondary = Assert.IsType<XElement>(layers[1]);
        Assert.Same(named["SecondaryMetricsPanel"], secondary);
        Assert.Equal(Wpf + "Grid", secondary.Name);
        Assert.Equal("0,2,0,0", (string?)secondary.Attribute("Margin"));
        var lowerColumns = secondary.Element(Wpf + "Grid.ColumnDefinitions")!.Elements(Wpf + "ColumnDefinition").ToList();
        Assert.Equal(6, lowerColumns.Count);
        Assert.All(lowerColumns, column => Assert.Equal("*", (string?)column.Attribute("Width")));
        Assert.All(lowerColumns, column => Assert.Null(column.Attribute("MinWidth")));
        Assert.All(lowerColumns, column => Assert.Null(column.Attribute("MaxWidth")));
        var lower = secondary.Elements(Wpf + "StackPanel").ToList();
        Assert.Equal(new[] { "MetricDuration", "MetricLan", "MetricJitter", "MetricWan", "MetricPacketLoss", "MetricTraffic" },
            lower.Select(item => (string?)item.Attribute(Xaml + "Name")).ToArray());
        for (var index = 0; index < lower.Count; index++)
        {
            var item = lower[index];
            Assert.Same(named[(string)item.Attribute(Xaml + "Name")!], item);
            Assert.Equal(index.ToString(), (string?)item.Attribute("Grid.Column"));
            Assert.Equal("Stretch", (string?)item.Attribute("HorizontalAlignment"));
            Assert.Equal("4,0", (string?)item.Attribute("Margin"));
            Assert.Null(item.Attribute("Visibility"));
            Assert.Null(item.Attribute("Width"));
        }

        AssertLowerLabel(named["MetricDuration"], "Metric_Duration");
        AssertLowerLabel(named["MetricLan"], "Metric_Lan");
        AssertLowerLabel(named["MetricJitter"], "Metric_Jitter");
        AssertLowerLabel(named["MetricWan"], "Metric_Wan");
        AssertLowerLabel(named["MetricPacketLoss"], "Metric_PacketLoss");
        AssertLowerLabel(named["MetricTraffic"], "Metric_Traffic");

        AssertLowerValue(named["MetricDuration"], "{Binding ElapsedSeconds, Converter={StaticResource DurationDisplayConverter}}", "{DynamicResource TextPrimaryBrush}");
        AssertLowerValue(named["MetricLan"], "{Binding LatencyMs, Converter={StaticResource LatencyDisplayConverter}}", "{DynamicResource SuccessBrush}");
        AssertLowerValue(named["MetricWan"], "{Binding WanLatencyMs, Converter={StaticResource LatencyDisplayConverter}}", "{DynamicResource WarningBrush}");
        AssertLowerValue(named["MetricTraffic"], "{Binding TotalBytes, Converter={StaticResource BytesDisplayConverter}}", "{DynamicResource TextPrimaryBrush}");

        // 抖动值仍由代码直接写入原生 TextBlock，不改成 Binding、Run 或其他控件。
        var jitterItem = named["MetricJitter"];
        var jitter = named["JitterText"];
        Assert.Equal(Wpf + "TextBlock", jitter.Name);
        Assert.Same(jitterItem, jitter.Parent);
        Assert.Equal("--", (string?)jitter.Attribute("Text"));
        Assert.Empty(jitter.Elements());
        Assert.Equal("Wrap", (string?)jitter.Attribute("TextWrapping"));
        Assert.Equal("Center", (string?)jitter.Attribute("TextAlignment"));
        Assert.Equal("20", (string?)jitter.Attribute("FontSize"));
        Assert.Equal("Bold", (string?)jitter.Attribute("FontWeight"));
        Assert.Equal("{DynamicResource TextPrimaryBrush}", (string?)jitter.Attribute("Foreground"));
        Assert.Equal("Center", (string?)jitter.Attribute("HorizontalAlignment"));

        // 丢包率主值仍由内联 Style 按空值/等级决定前景；只增加居中换行，不改任何触发条件或颜色。
        var packetItem = named["MetricPacketLoss"];
        var packetChildren = packetItem.Elements(Wpf + "TextBlock").ToList();
        Assert.Equal(3, packetChildren.Count); // 标签 + 丢包率主值 + 收/发计数附注。
        var packetValue = packetChildren[1];
        Assert.Equal("{Binding PacketLossDisplay, Mode=OneWay}", (string?)packetValue.Attribute("Text"));
        Assert.Equal("20", (string?)packetValue.Attribute("FontSize"));
        Assert.Equal("Bold", (string?)packetValue.Attribute("FontWeight"));
        Assert.Equal("Wrap", (string?)packetValue.Attribute("TextWrapping"));
        Assert.Null(packetValue.Attribute("Foreground"));
        var packetStyle = Assert.IsType<XElement>(packetValue.Element(Wpf + "TextBlock.Style")?.Element(Wpf + "Style"));
        Assert.Equal("TextBlock", (string?)packetStyle.Attribute("TargetType"));
        var packetSetter = Assert.Single(packetStyle.Elements(Wpf + "Setter"));
        Assert.Equal("Foreground", (string?)packetSetter.Attribute("Property"));
        Assert.Equal("{DynamicResource SuccessBrush}", (string?)packetSetter.Attribute("Value"));
        var packetTriggers = packetStyle.Element(Wpf + "Style.Triggers")!.Elements(Wpf + "DataTrigger").ToList();
        Assert.Equal(3, packetTriggers.Count);
        Assert.Equal(("PacketLossPercent", "{x:Null}", "{DynamicResource TextPrimaryBrush}"), TriggerContract(packetTriggers[0]));
        Assert.Equal(("PacketLossLevel", "1", "{DynamicResource WarningBrush}"), TriggerContract(packetTriggers[1]));
        Assert.Equal(("PacketLossLevel", "2", "{DynamicResource ErrorBrush}"), TriggerContract(packetTriggers[2]));

        var detail = packetChildren[2];
        Assert.Equal("{Binding PacketLossDetail}", (string?)detail.Attribute("Text"));
        Assert.Equal("11", (string?)detail.Attribute("FontSize"));
        Assert.Equal("{DynamicResource TextMutedBrush}", (string?)detail.Attribute("Foreground"));
        Assert.Equal("0,2,0,0", (string?)detail.Attribute("Margin"));
        Assert.Equal("Center", (string?)detail.Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string?)detail.Attribute("TextAlignment"));
        Assert.Equal("Wrap", (string?)detail.Attribute("TextWrapping"));

        // 九项全部文字：显式 Wrap（绝不是默认 WrapWithOverflow）、无省略/裁切属性、标签 12 / 主值 20 粗体的层级不变。
        var metricTexts = metrics.Descendants(Wpf + "TextBlock").ToList();
        Assert.Equal(19, metricTexts.Count); // 9 标签 + 9 主值 + 1 条丢包明细。
        Assert.All(metricTexts, text =>
        {
            Assert.Equal("Wrap", (string?)text.Attribute("TextWrapping"));
            Assert.Null(text.Attribute("TextTrimming"));
            Assert.Null(text.Attribute("MaxWidth"));
            Assert.Null(text.Attribute("MaxHeight"));
            Assert.Null(text.Attribute("Height"));
            Assert.Null(text.Attribute("Width"));
            Assert.Equal("Center", (string?)text.Attribute("TextAlignment"));
            Assert.Equal("Center", (string?)text.Attribute("HorizontalAlignment"));
        });
        Assert.Equal(9, metricTexts.Count(text => (string?)text.Attribute("FontSize") == "20" && (string?)text.Attribute("FontWeight") == "Bold"));
        Assert.Equal(9, metricTexts.Count(text => (string?)text.Attribute("FontSize") == "12" && (string?)text.Attribute("Foreground") == "{DynamicResource TextMutedBrush}"));
        Assert.Equal(1, metricTexts.Count(text => (string?)text.Attribute("FontSize") == "11"));
    }

    [Fact]
    public void Code_hiding_and_startup_drop_legacy_chrome_but_keep_close_residency_tray_centering_and_chart_animation()
    {
        var mainCode = ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "MainWindow.xaml.cs"));
        var appCode = ReadmeAssertions.ReadSourceFile("App.xaml.cs");

        Assert.Matches(@"public\s+partial\s+class\s+MainWindow\s*:\s*Wpf\.Ui\.Controls\.FluentWindow", mainCode);
        foreach (var forbidden in new[]
                 {
                     "WindowHelper.ApplyWindowChrome", "ThemeService.ThemeChanged", "OnStateChanged", "StateChanged +=",
                     "MaxHeight", "MaxWidth", "MinimizeBtn_Click", "MaximizeBtn_Click", "CloseBtn_Click",
                 })
        {
            Assert.DoesNotContain(forbidden, mainCode, StringComparison.Ordinal);
        }

        // 托盘/驻留/强制退出/居中 16:9/图表聚焦动画/横向滚轮/通知订阅全部保留。
        foreach (var required in new[]
                 {
                     "SetupTray();", "TrayIcon.Init(this", "onShow: ShowFromTray", "exit: ForceClose", "LocalizationService.LanguageChanged += OnLanguageChanged",
                     "private void ShowFromTray()", "Show();", "WindowState = WindowState.Normal;", "Activate();",
                     "InvokeTestCommand(TestMode mode)", "InvokeCancelCommand()", "TrayIcon.RebuildMenu()",
                     "private bool _isReallyClosing;", "protected override void OnClosing(CancelEventArgs e)",
                     "if (!_isReallyClosing && !Environment.HasShutdownStarted)", "e.Cancel = true;", "Hide();", "base.OnClosing(e);",
                     "public void ForceClose() { _isReallyClosing = true; Application.Current.Shutdown(); }",
                     "Height = Width * 9.0 / 16.0;", "MinWidth = Width * 0.8;", "MinHeight = Height * 0.8;",
                     "Left = (area.Width - Width) / 2 + area.Left;", "Top = (area.Height - Height) / 2 + area.Top;",
                     "Height = Width * 9.0 / 16.0;", "DataContextChanged +=", "vm.TestCompletedNotify +=",
                     "public void ClosePage()", "OnHorizontalMouseWheel", "sv.ScrollToHorizontalOffset", "public void SetChartFocus(TestMode? mode)",
                     "From = DlCol.Width", "From = UlCol.Width", "DlCol.BeginAnimation", "UlCol.BeginAnimation",
                 })
        {
            Assert.Contains(required, mainCode, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("StateChanged", mainCode, StringComparison.Ordinal);
        Assert.DoesNotContain("private void Minimize", mainCode, StringComparison.Ordinal);
        Assert.DoesNotContain("private void Maximize", mainCode, StringComparison.Ordinal);
        Assert.DoesNotContain("private void CloseBtn", mainCode, StringComparison.Ordinal);

        // App.xaml.cs：只移除主窗 SourceInitialized → WindowHelper.ApplyWindowChrome 的旧 DWM 订阅，其余启动流程保持。
        Assert.DoesNotMatch(new Regex(@"mainWindow\.SourceInitialized\s*\+="), appCode);
        Assert.DoesNotMatch(new Regex(@"WindowHelper\.ApplyWindowChrome\s*\("), appCode);
        Assert.DoesNotContain("Helpers.WindowHelper.ApplyWindowChrome(mainWindow)", appCode, StringComparison.Ordinal);
        Assert.Contains("var mainViewModel = _serviceProvider.GetRequiredService<MainViewModel>();", appCode, StringComparison.Ordinal);
        Assert.Contains("var mainWindow = new MainWindow", appCode, StringComparison.Ordinal);
        Assert.Contains("DataContext = mainViewModel", appCode, StringComparison.Ordinal);
        Assert.Contains("mainWindow.Show();", appCode, StringComparison.Ordinal);
        Assert.Contains("Application.Current.MainWindow = mainWindow;", appCode, StringComparison.Ordinal);
        Assert.DoesNotMatch(new Regex(@"SourceInitialized\s*\+="), appCode);
    }

    /// <summary>
    /// F1 回归守卫：11 个迁移按钮不得再用字符串 Content（会被 NST 隐式 TextBlock 样式改写前景），
    /// 必须用显式 TextBlock 承载原 DynamicResource 文案，并把本地 Foreground 绑定到所属 ui:Button 的实际 Foreground。
    /// </summary>
    private static void AssertMetricLabelTypography(XElement label, string resourceKey)
    {
        Assert.Equal("{DynamicResource " + resourceKey + "}", (string?)label.Attribute("Text"));
        Assert.Equal("12", (string?)label.Attribute("FontSize"));
        Assert.Equal("{DynamicResource TextMutedBrush}", (string?)label.Attribute("Foreground"));
        Assert.Equal("Center", (string?)label.Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string?)label.Attribute("TextAlignment"));
        Assert.Equal("Wrap", (string?)label.Attribute("TextWrapping"));
        Assert.Empty(label.Elements());
    }

    private static void AssertUpperMetric(XElement item, string labelResourceKey, string foreground, string symbol, string valueBinding)
    {
        var texts = item.Elements(Wpf + "TextBlock").ToList();
        Assert.Equal(2, texts.Count);
        AssertMetricLabelTypography(texts[0], labelResourceKey);
        var value = texts[1];
        Assert.Equal("20", (string?)value.Attribute("FontSize"));
        Assert.Equal("Bold", (string?)value.Attribute("FontWeight"));
        Assert.Equal(foreground, (string?)value.Attribute("Foreground"));
        Assert.Equal("Center", (string?)value.Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string?)value.Attribute("TextAlignment"));
        Assert.Equal("Wrap", (string?)value.Attribute("TextWrapping"));
        Assert.Null(value.Attribute("Text"));
        var runs = value.Elements(Wpf + "Run").ToList();
        Assert.Equal(2, runs.Count);
        Assert.Equal(symbol, (string?)runs[0].Attribute("Text"));
        Assert.Equal(valueBinding, (string?)runs[1].Attribute("Text"));
    }

    private static void AssertLowerLabel(XElement item, string labelResourceKey)
    {
        var label = item.Elements(Wpf + "TextBlock").First();
        AssertMetricLabelTypography(label, labelResourceKey);
    }

    private static XElement AssertLowerValue(XElement item, string valueBinding, string foreground)
    {
        var texts = item.Elements(Wpf + "TextBlock").ToList();
        Assert.Equal(2, texts.Count);
        var value = texts[1];
        Assert.Equal(valueBinding, (string?)value.Attribute("Text"));
        Assert.Equal("20", (string?)value.Attribute("FontSize"));
        Assert.Equal("Bold", (string?)value.Attribute("FontWeight"));
        Assert.Equal(foreground, (string?)value.Attribute("Foreground"));
        Assert.Equal("Center", (string?)value.Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string?)value.Attribute("TextAlignment"));
        Assert.Equal("Wrap", (string?)value.Attribute("TextWrapping"));
        Assert.Empty(value.Elements());
        return value;
    }

    private static (string Path, string Value, string Foreground) TriggerContract(XElement trigger)
    {
        var binding = (string?)trigger.Attribute("Binding");
        Assert.NotNull(binding);
        Assert.StartsWith("{Binding ", binding);
        Assert.EndsWith("}", binding);
        var path = binding!["{Binding ".Length..^1];
        var setter = Assert.Single(trigger.Elements(Wpf + "Setter"));
        Assert.Equal("Foreground", (string?)setter.Attribute("Property"));
        return (path, (string?)trigger.Attribute("Value") ?? string.Empty, (string?)setter.Attribute("Value") ?? string.Empty);
    }

    private static XElement AssertExplicitButtonText(XElement button, string resourceKey)
    {
        Assert.Null(button.Attribute("Content"));
        var label = Assert.Single(button.Elements(Wpf + "TextBlock"));
        Assert.Equal(Wpf + "TextBlock", label.Name);
        Assert.Equal($"{{DynamicResource {resourceKey}}}", (string?)label.Attribute("Text"));
        Assert.Equal(ButtonTextForegroundBinding, (string?)label.Attribute("Foreground"));
        Assert.Null(label.Attribute("Style"));
        Assert.Empty(label.Elements());
        return label;
    }

    private static Dictionary<string, string> SetterMap(XElement style)
        => style.Elements(Wpf + "Setter").ToDictionary(
            setter => (string)setter.Attribute("Property")!,
            setter => (string?)setter.Attribute("Value") ?? string.Empty,
            StringComparer.Ordinal);

    private static void AssertEqualSetters(Dictionary<string, string> expected, Dictionary<string, string> actual, string styleName)
    {
        Assert.True(expected.Count == actual.Count,
            $"{styleName} Setter 数量应为 {expected.Count}，实际 {actual.Count}：{string.Join(", ", actual.Keys)}");
        foreach (var (property, value) in expected)
        {
            Assert.True(actual.TryGetValue(property, out var actualValue), $"{styleName} 缺少 Setter {property}");
            Assert.Equal(value, actualValue);
        }
    }

    private static string CardCornerRadius(XElement card)
    {
        var resources = card.Element(Ui + "Card.Resources");
        Assert.True(resources is not null, "ui:Card 缺少局部 ui:Card.Resources 圆角覆盖");
        var radius = Assert.Single(resources!.Elements(Wpf + "CornerRadius"));
        Assert.Equal("ControlCornerRadius", (string?)radius.Attribute(Xaml + "Key"));
        return radius.Value.Trim();
    }

    private static Dictionary<string, string> BrushColors(string themeFile)
    {
        var root = ThemeXaml(themeFile).Root!;
        return root.Elements(Wpf + "SolidColorBrush").ToDictionary(
            brush => (string)brush.Attribute(Xaml + "Key")!,
            brush => (string)brush.Attribute("Color")!,
            StringComparer.OrdinalIgnoreCase);
    }
}
