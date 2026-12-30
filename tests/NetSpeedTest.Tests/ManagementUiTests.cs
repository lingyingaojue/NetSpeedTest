using System.Collections.ObjectModel;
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
using NetSpeedTest.ViewModels;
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
                var adaptive = Assert.Single(FindVisualChildren<Wpf.Ui.Controls.ToggleSwitch>(content),
                    toggle => IsEffectivelyVisible(toggle, settings));
                Assert.Equal(strings["Mg_On"], adaptive.OnContent);
                Assert.Equal(strings["Mg_Off"], adaptive.OffContent);
                Assert.Equal(strings["Set_AdaptiveMode"], Assert.IsType<TextBlock>(AutomationProperties.GetLabeledBy(adaptive)).Text);
                adaptive.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
                ArrangeManagementPage(settings);
                Assert.True(stub.AdaptiveThreadsEnabled);
                Assert.False(slider.IsEnabled);
                Assert.Contains(FindVisualChildren<TextBlock>(content), t => t.Text == (string)strings["Set_AdaptiveHint"]
                    && IsEffectivelyVisible(t, settings));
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
                var status = Assert.Single(FindVisualChildren<TextBlock>(history), t => t.Text == (language == "zh-CN" ? "暂无测速记录" : "No test results yet"));
                Assert.True(IsEffectivelyVisible(status, history));
                var details = Assert.Single(FindVisualChildren<Button>(history), b => Equals(b.Content, strings["Mg_RecordDetails"]));
                var export = Assert.Single(FindVisualChildren<Button>(history), b => Equals(b.Content, strings["Hist_Export"]));
                Assert.False(details.IsEnabled);
                Assert.False(export.IsEnabled);
                var record = new SpeedTestResult { Id = 1, TestType = TestMode.Full.ToTestType() };
                stub.Records.Add(record);
                ArrangeManagementPage(history);
                Assert.False(IsEffectivelyVisible(status, history));
                Assert.True(export.IsEnabled);
                Assert.False(details.IsEnabled);
                grid.SetCurrentValue(Selector.SelectedIndexProperty, 0);
                ArrangeManagementPage(history);
                Assert.Same(record, stub.SelectedRecord);
                Assert.True(details.IsEnabled);
                Assert.Contains(FindVisualChildren<TextBlock>(grid), t => Equals(t.Text, strings["Mode_Full"]));
                Assert.Equal(TestMode.Full.ToTestType(), record.TestType);
                // 切页时旧数据仍在，旧选择不能触发导出、详情或删除。
                stub.IsLoading = true;
                ArrangeManagementPage(history);
                Assert.True(IsEffectivelyVisible(status, history));
                Assert.Equal(strings["Mg_HistoryLoading"], status.Text);
                Assert.False(grid.IsEnabled);
                Assert.False(details.IsEnabled);
                Assert.False(export.IsEnabled);
                Assert.False(Assert.Single(FindVisualChildren<Button>(history), b => Equals(b.Content, strings["Hist_Delete"])).IsEnabled);

                using var ctx = new WebApiTestContext();
                var profileVm = CreateProfileEditor(ctx);
                var profiles = new ProfileConfigPage { DataContext = profileVm };
                ArrangeManagementPage(profiles);
                Assert.Same(profileVm.SelectedProfile, Assert.Single(FindVisualChildren<ListBox>(profiles)).SelectedItem);
                var remove = Assert.Single(FindVisualChildren<Button>(profiles), b => Equals(b.Content, strings["Mg_Remove"]));
                Assert.Equal(profileVm.Profiles[0].DownloadUrls[0], remove.CommandParameter);
                Assert.Same(profileVm.RemoveDownloadUrlCommand, remove.Command);
                Assert.True(BoundsInRoot(remove, profiles).Right <= profiles.ActualWidth);
            }
            finally
            {
                dictionaries.Remove(strings);
                ThemeService.Apply(ThemeMode.Dark);
            }
        });
    }

    [Theory]
    [InlineData("light", "zh-CN")]
    [InlineData("dark", "en-US")]
    public void Profile_editor_keeps_long_lists_local_and_resets_when_switching_profile(string theme, string language)
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost("1000x563", theme, language);
            using var ctx = new WebApiTestContext();
            var vm = CreateProfileEditor(ctx);
            var urls = Enumerable.Range(0, 14).Select(i => $"https://example.org/{i}/{new string('x', 100)}").ToList();
            vm.Profiles[0].DownloadUrls = urls;
            var other = new SpeedTestProfile { Name = "Office", UploadUrls = urls };
            vm.Profiles.Add(other);
            var page = new ProfileConfigPage { DataContext = vm };
            host.Stub.CurrentPage = page;
            host.Layout();
            var list = Assert.IsType<ListBox>(page.FindName("ProfileList"));
            var editor = Assert.IsType<ScrollViewer>(page.FindName("UrlEditor"));
            var nameField = Assert.Single(FindVisualChildren<TextBox>(page),
                input => AutomationProperties.GetName(input) == LocalizationService.Get("Mg_ProfileName"));
            var nameBounds = BoundsInRoot(nameField, host.Root);
            Assert.True(editor.ScrollableHeight > 0);
            Assert.Equal(0, editor.ScrollableWidth);
            editor.ScrollToEnd();
            host.Layout();
            Assert.True(editor.VerticalOffset > 0);
            Assert.Equal(nameBounds, BoundsInRoot(nameField, host.Root));
            AssertHittable(nameField, host.Root);
            Assert.Equal(vm.Profiles[0].Name, nameField.Text);
            nameField.SetCurrentValue(TextBox.TextProperty, "Unsaved draft");
            Assert.Equal("Unsaved draft", vm.ProfileName);
            Assert.NotEqual(vm.ProfileName, vm.Profiles[0].Name);
            list.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            host.Layout();
            Assert.Same(other, vm.SelectedProfile);
            Assert.Equal(other.Name, nameField.Text);
            Assert.True(editor.ScrollableHeight > 0);
            Assert.Equal(0, editor.VerticalOffset);
            var remove = Assert.Single(FindVisualChildren<Button>(editor), button => Equals(button.CommandParameter, urls[0]));
            Assert.Same(vm.RemoveUploadUrlCommand, remove.Command);
            AssertHittable(remove, host.Root);
            list.SetCurrentValue(Selector.SelectedIndexProperty, -1);
            host.Layout();
            Assert.False(IsEffectivelyVisible(editor, host.Root));
            Assert.Contains(FindVisualChildren<TextBlock>(page), t => t.Text == LocalizationService.Get("Mg_PickProfile")
                && IsEffectivelyVisible(t, host.Root));
        });
    }

    private static ProfileViewModel CreateProfileEditor(WebApiTestContext ctx)
    {
        var first = new SpeedTestProfile
        {
            Name = new string('N', 90),
            DownloadUrls = ["https://example.org/" + new string('d', 160)]
        };
        return new ProfileViewModel(ctx.Profiles) { Profiles = [first], SelectedProfile = first };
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
        private bool _adaptiveThreadsEnabled;
        public bool AdaptiveThreadsEnabled { get => _adaptiveThreadsEnabled; set => SetProperty(ref _adaptiveThreadsEnabled, value); }
        public bool IncludeVirtualAdapters { get; set; }
        public bool CompensationEnabled { get; set; }
        public string[] ThemeOptions { get; } = ["Dark", "Light"];
        public string[] LanguageOptions { get; } = ["简体中文", "English"];
        public int ThemeIndex { get; set; }
        public int LanguageIndex { get; set; }
        public ObservableCollection<SpeedTestResult> Records { get; } = [];
        public bool HasHistory => Records.Count > 0;
        public ManagementPreview() => Records.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasHistory));
        public SpeedTestResult? SelectedRecord { get; set; }
        private bool _isLoading;
        public bool IsLoading { get => _isLoading; set => SetProperty(ref _isLoading, value); }
    }
}
