using System.IO;
using System.Xml.Linq;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// 设置页的静态结构守卫。首页最近结果由 MainWindowUiStructureTests 覆盖。
/// </summary>
public class SettingsWindowUiStructureTests
{
    private static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Ui = "http://schemas.lepo.co/wpfui/2022/xaml";

    private static string SettingsSource() => ReadmeAssertions.ReadSourceFile(Path.Combine("Views", "SettingsWindow.xaml"));

    private static XDocument SettingsXaml() => XDocument.Parse(SettingsSource());

    private static XDocument StylesXaml() => XDocument.Parse(ReadmeAssertions.ReadSourceFile(Path.Combine("Resources", "Styles.xaml")));

    [Fact]
    public void Settings_page_pins_categories_and_actions_above_and_below_scrolling_content()
    {
        var root = SettingsXaml().Root!;
        Assert.Equal("NetSpeedTest.Views.SettingsPage", (string?)root.Attribute(Xaml + "Class"));

        var grid = Assert.IsType<XElement>(root.Element(Wpf + "Grid"));
        var rows = grid.Element(Wpf + "Grid.RowDefinitions")!.Elements(Wpf + "RowDefinition")
            .Select(row => (string?)row.Attribute("Height")).ToArray();
        Assert.Equal(new[] { "Auto", "Auto", "*", "Auto" }, rows);

        var categories = Assert.Single(grid.Descendants(Wpf + "ListBox"));
        Assert.Equal("1", (string?)categories.Parent!.Attribute("Grid.Row"));
        Assert.Equal("5", (string?)Assert.Single(categories.Descendants(Wpf + "UniformGrid")).Attribute("Columns"));
        Assert.DoesNotContain(categories.Ancestors(), element => element.Name == Wpf + "ScrollViewer");

        var scroll = Assert.Single(grid.Elements(Wpf + "ScrollViewer"));
        Assert.Equal("2", (string?)scroll.Attribute("Grid.Row"));
        Assert.Equal("Auto", (string?)scroll.Attribute("VerticalScrollBarVisibility"));
        Assert.Equal("Disabled", (string?)scroll.Attribute("HorizontalScrollBarVisibility"));

        // 底部保存/取消栏位于独立的 Auto 行，不属于 ScrollViewer 内容，因此不会和内容重叠。
        var actionBar = grid.Elements(Wpf + "Border")
            .Single(border => border.Elements(Wpf + "StackPanel").Any(panel => panel.Elements(Wpf + "Button").Any()));
        Assert.Equal("3", (string?)actionBar.Attribute("Grid.Row"));
        Assert.Equal(new[] { "{Binding SaveCommand}", "{Binding CancelCommand}" },
            actionBar.Descendants(Wpf + "Button").Select(b => (string?)b.Attribute("Command")));
        Assert.DoesNotContain(actionBar.Elements(), element => element.Name == Wpf + "ScrollViewer");

        // 五个分类视图仍在同一滚动 Grid 中，由 SelectedCategoryIndex 切换。
        var categoryPanels = scroll.Descendants(Wpf + "StackPanel")
            .Where(panel => panel.Elements(Wpf + "StackPanel.Style").Any())
            .ToList();
        Assert.Equal(5, categoryPanels.Count);
        for (var index = 0; index < 5; index++)
        {
            var trigger = categoryPanels[index].Descendants(Wpf + "DataTrigger").Single();
            Assert.Equal($"{{Binding SelectedCategoryIndex}}", (string?)trigger.Attribute("Binding"));
            Assert.Equal(index.ToString(), (string?)trigger.Attribute("Value"));
        }
    }

    [Fact]
    public void Every_setting_is_its_own_CardControl_based_on_official_wpfui_style()
    {
        var root = SettingsXaml().Root!;

        // 设置项不再堆叠在同一横向 StackPanel 中：每项一张独立卡片。
        var cards = root.Descendants(Ui + "CardControl").ToList();
        Assert.Equal(20, cards.Count);
        Assert.All(cards, card =>
        {
            Assert.Equal("{StaticResource SettingCard}", (string?)card.Attribute("Style"));
            var header = card.Element(Ui + "CardControl.Header");
            Assert.NotNull(header);
            Assert.Single(header!.Elements(Wpf + "TextBlock"));
            Assert.Equal("{StaticResource SettingTitle}", (string?)header.Elements(Wpf + "TextBlock").Single().Attribute("Style"));
        });

        // 本地显式 Style 必须 BasedOn 官方 CardControl，否则会丢掉官方模板（标题与卡片背景不显示）。
        var settingCardStyle = root.Descendants(Wpf + "Style")
            .Single(style => (string?)style.Attribute(Xaml + "Key") == "SettingCard");
        Assert.Equal("{StaticResource {x:Type ui:CardControl}}", (string?)settingCardStyle.Attribute("BasedOn"));

        // Slider 控件仍保留独立数值文本列并限定在各自卡片内部。
        Assert.Equal(11, root.Descendants(Wpf + "Slider").Count());
        Assert.All(root.Descendants(Wpf + "Slider"), slider =>
        {
            Assert.Equal("210", (string?)slider.Attribute("Width"));
            Assert.NotNull(slider.Attribute("Minimum"));
            Assert.NotNull(slider.Attribute("Maximum"));
            Assert.StartsWith("{Binding ", (string?)slider.Attribute("Value"));
        });
    }

    [Fact]
    public void Boolean_settings_use_localized_two_way_switches_with_card_labels()
    {
        var root = SettingsXaml().Root!;
        var switches = root.Descendants(Ui + "ToggleSwitch").ToList();
        Assert.Equal(3, switches.Count);
        foreach (var (name, label) in new[]
                 {
                     ("AdaptiveThreadsEnabled", "Set_AdaptiveMode"),
                     ("IncludeVirtualAdapters", "Set_IncludeVirtualAdapters"),
                     ("CompensationEnabled", "Set_CompEnable")
                 })
        {
            var toggle = Assert.Single(switches, t => (string?)t.Attribute("IsChecked") == $"{{Binding {name}, Mode=TwoWay}}");
            var card = Assert.Single(toggle.Ancestors(Ui + "CardControl"));
            var header = Assert.Single(card.Element(Ui + "CardControl.Header")!.Elements(Wpf + "TextBlock"));
            Assert.Equal($"{{DynamicResource {label}}}", (string?)header.Attribute("Text"));
        }
    }

    [Fact]
    public void Category_list_has_full_row_hit_target_and_selected_foreground_binding()
    {
        var root = SettingsXaml().Root!;
        var listBox = Assert.Single(root.Descendants(Wpf + "ListBox"));

        Assert.Equal("{Binding Categories}", (string?)listBox.Attribute("ItemsSource"));
        Assert.Equal("{Binding SelectedCategoryIndex, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}", (string?)listBox.Attribute("SelectedIndex"));
        Assert.Equal("Stretch", (string?)listBox.Attribute("HorizontalContentAlignment"));

        var itemStyle = listBox.Element(Wpf + "ListBox.ItemContainerStyle")!.Element(Wpf + "Style")!;
        Assert.Equal("ListBoxItem", (string?)itemStyle.Attribute("TargetType"));
        var setters = itemStyle.Elements(Wpf + "Setter")
            .ToDictionary(setter => (string)setter.Attribute("Property")!, setter => (string?)setter.Attribute("Value"));
        Assert.Equal("Stretch", setters["HorizontalContentAlignment"]);
        Assert.Equal("Hand", setters["Cursor"]);
        Assert.NotEqual("False", setters.GetValueOrDefault("IsHitTestVisible"));

        var template = Assert.Single(itemStyle.Descendants(Wpf + "ControlTemplate"));
        Assert.Equal("ListBoxItem", (string?)template.Attribute("TargetType"));
        Assert.Contains(template.Descendants(Wpf + "Border"), border => (string?)border.Attribute("Padding") == "{TemplateBinding Padding}");
        Assert.Contains(template.Descendants(Wpf + "ControlTemplate.Triggers").SelectMany(t => t.Elements(Wpf + "Trigger")),
            trigger => (string?)trigger.Attribute("Property") == "IsSelected");

        var text = Assert.Single(listBox.Element(Wpf + "ListBox.ItemTemplate")!
            .Element(Wpf + "DataTemplate")!.Descendants(Wpf + "TextBlock"));
        Assert.Equal("{Binding Foreground, RelativeSource={RelativeSource AncestorType={x:Type ListBoxItem}}}", (string?)text.Attribute("Foreground"));
    }

    [Fact]
    public void ComboBoxes_in_settings_use_official_wpfui_templates_without_custom_dropdown_overlay()
    {
        var root = SettingsXaml().Root!;
        var combos = root.Descendants(Wpf + "ComboBox").ToList();
        Assert.Equal(2, combos.Count);
        Assert.All(combos, combo =>
        {
            Assert.Null(combo.Attribute("Template"));
            Assert.Null(combo.Attribute("Style"));
        });

        var styles = StylesXaml().Root!;
        var comboStyle = styles.Elements(Wpf + "Style").Single(style => (string?)style.Attribute("TargetType") == "ComboBox");
        Assert.Equal("{StaticResource {x:Type ComboBox}}", (string?)comboStyle.Attribute("BasedOn"));
        Assert.Null(comboStyle.Element(Wpf + "Setter.Value")?.Element(Wpf + "ControlTemplate"));
        Assert.DoesNotContain(comboStyle.Descendants(), element => element.Name == Wpf + "ControlTemplate");

        var itemStyle = styles.Elements(Wpf + "Style").Single(style => (string?)style.Attribute("TargetType") == "ComboBoxItem");
        Assert.Equal("{StaticResource {x:Type ComboBoxItem}}", (string?)itemStyle.Attribute("BasedOn"));
        Assert.DoesNotContain(itemStyle.Descendants(), element => element.Name == Wpf + "ControlTemplate");
    }

}
