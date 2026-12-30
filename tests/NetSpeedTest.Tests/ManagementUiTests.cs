using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Xml.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Views;
using Xunit;

namespace NetSpeedTest.Tests;

public class ManagementUiTests
{
    [Theory]
    [InlineData("HistoryWindow", "Nav_History", "DeleteRecord,ClearAllRecords,ExportCsv,PreviousPage,NextPage")]
    [InlineData("ProfileConfigWindow", "Nav_Profiles", "ImportConfig,ExportConfig,CreateProfile,DeleteProfile,SaveProfileName,AddDownloadUrl,RemoveDownloadUrl,AddUploadUrl,RemoveUploadUrl")]
    [InlineData("SettingsWindow", "Nav_Settings", "Save,Cancel,CloseAd")]
    public void Each_management_page_retains_its_title_and_actions(string file, string title, string actions)
    {
        var root = XDocument.Parse(ReadmeAssertions.ReadSourceFile(Path.Combine("Views", file + ".xaml")));
        Assert.Single(root.Descendants(), item => (string?)item.Attribute("Style") == "{StaticResource NstPageTitle}"
            && (string?)item.Attribute("Text") == $"{{DynamicResource {title}}}");
        foreach (var action in actions.Split(','))
            Assert.Single(root.Descendants().Attributes("Command"), a => a.Value.Contains(action + "Command", StringComparison.Ordinal));
    }
}

// Use the single existing STA host. No persisted settings, profile service, database or live window.
public partial class ThemeIntegrationTests
{
    [Theory]
    [InlineData(ThemeMode.Dark, "zh-CN")]
    [InlineData(ThemeMode.Light, "en-US")]
    public void Management_pages_load_localized_labels_and_keep_controls_usable_at_compact_size(ThemeMode theme, string language)
    {
        _wpf.Run(() =>
        {
            ThemeService.Apply(theme);
            var dictionaries = _wpf.Application.Resources.MergedDictionaries;
            var strings = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/NetSpeedTest;component/Languages/Strings.{language}.xaml")
            };
            dictionaries.Insert(0, strings);
            try
            {
                var stub = new ManagementPreview();
                var settings = new SettingsPage { DataContext = stub };
                ArrangeManagementPage(settings);
                var tabs = Assert.Single(FindVisualChildren<ListBox>(settings));
                Assert.Equal(language == "zh-CN" ? "设置分类" : "Settings categories", AutomationProperties.GetName(tabs));
                var content = Assert.IsType<ScrollViewer>(settings.FindName("SettingsScroll"));
                var save = Assert.Single(FindVisualChildren<Button>(settings), b => Equals(b.Content, strings["Save"]));
                var footer = BoundsInRoot(save, settings);
                Assert.False(footer.IsEmpty);
                var viewport = BoundsInRoot(content, settings);
                Assert.True(footer.Top >= viewport.Bottom && footer.Bottom <= settings.ActualHeight + 0.5,
                    $"Viewport: {viewport}, Save: {footer}, page height: {settings.ActualHeight}");
                Assert.True(content.ScrollableHeight > 0);

                var slider = Assert.Single(FindVisualChildren<Slider>(settings), s => s.Maximum == 1024);
                Assert.Equal(stub.ThreadCount, slider.Value);
                Assert.Equal(strings["Set_Concurrency"], Assert.IsType<TextBlock>(AutomationProperties.GetLabeledBy(slider)).Text);
                slider.SetCurrentValue(RangeBase.ValueProperty, 64d);
                Assert.Equal(64, stub.ThreadCount);
                content.ScrollToBottom();
                ArrangeManagementPage(settings);
                Assert.True(content.VerticalOffset > 0);
                Assert.Equal(footer, BoundsInRoot(save, settings));

                for (var i = 1; i <= 4; i++)
                {
                    tabs.SetCurrentValue(Selector.SelectedIndexProperty, i);
                    ArrangeManagementPage(settings);
                    Assert.Equal(i, stub.SelectedCategoryIndex);
                    Assert.Equal(0, content.VerticalOffset);
                    Assert.Equal(footer, BoundsInRoot(save, settings));
                }
                Assert.Equal(2, FindVisualChildren<ComboBox>(content).Count(c => IsEffectivelyVisible(c, settings) && c.ActualWidth > 0));

                var history = new HistoryPage { DataContext = stub };
                ArrangeManagementPage(history);
                var grid = Assert.Single(FindVisualChildren<DataGrid>(history));
                Assert.Equal(13, grid.Columns.Count);
                Assert.Equal(strings["Hist_Time"], grid.Columns[0].Header);
                Assert.All(grid.Columns, column => Assert.False(string.IsNullOrWhiteSpace(column.Header as string)));
                Assert.True(grid.ActualHeight > grid.ColumnHeaderHeight + grid.RowHeight);
                Assert.Contains(FindVisualChildren<TextBlock>(history), t => t.Text == (language == "zh-CN" ? "暂无测速记录" : "No test results yet"));

                var profiles = new ProfileConfigPage { DataContext = stub };
                ArrangeManagementPage(profiles);
                Assert.Same(stub.SelectedProfile, Assert.Single(FindVisualChildren<ListBox>(profiles)).SelectedItem);
                var remove = Assert.Single(FindVisualChildren<Button>(profiles), b => Equals(b.Content, strings["Mg_Remove"]));
                Assert.Equal(stub.SelectedProfile.DownloadUrls[0], remove.CommandParameter);
                Assert.True(BoundsInRoot(remove, profiles).Right <= profiles.ActualWidth);
            }
            finally
            {
                dictionaries.Remove(strings);
                ThemeService.Apply(ThemeMode.Dark);
            }
        });
    }

    private static void ArrangeManagementPage(UserControl page)
    {
        page.Measure(new Size(740, 470));
        page.Arrange(new Rect(0, 0, 740, 470));
        page.UpdateLayout();
        page.Dispatcher.Invoke(DispatcherPriority.Background, new Action(page.UpdateLayout));
    }

    private sealed class ManagementPreview : ObservableObject
    {
        public string[] Categories { get; } = new[] { "Params", "Network", "Comp", "Ads", "Appearance" }
            .Select(key => LocalizationService.Get("Set_Cat_" + key)).ToArray();
        private int _category;
        public int SelectedCategoryIndex { get => _category; set => SetProperty(ref _category, value); }
        public int ThreadCount { get; set; } = 128;
        public bool AdaptiveThreadsEnabled { get; set; }
        public string[] ThemeOptions { get; } = ["Dark", "Light"];
        public string[] LanguageOptions { get; } = ["简体中文", "English"];
        public int ThemeIndex { get; set; }
        public int LanguageIndex { get; set; }
        public SpeedTestResult[] Records { get; } = [];
        public SpeedTestResult? SelectedRecord { get; set; }
        public bool IsLoading => false;
        public SpeedTestProfile SelectedProfile { get; set; } = new()
        {
            Name = new string('N', 90),
            DownloadUrls = ["https://example.org/" + new string('d', 160)]
        };
        public SpeedTestProfile[] Profiles => [SelectedProfile];
    }
}
