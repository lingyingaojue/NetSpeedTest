using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using NetSpeedTest.Helpers;
using NetSpeedTest.Services;
using NetSpeedTest.Views;
using Xunit;

namespace NetSpeedTest.Tests;

public partial class ThemeIntegrationTests
{
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Motion_styles_reach_navigation_actions_mode_segments_and_adapter_rows(string theme)
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost("1000x563", theme, "zh-CN");
            static void AssertMotion(FrameworkElement element) =>
                Assert.True(InteractionMotion.GetIsEnabled(element), $"{element.GetType().Name} {element.Name} 未接入点击动效");

            Assert.All(NavigationButtons(host), AssertMotion);
            AssertMotion(host.Find<ToggleButton>("CompactNavigation"));
            AssertMotion(host.Find<Button>("StartButton"));
            AssertMotion(host.Find<Button>("ManageProfiles"));
            AssertMotion(host.Find<Button>("CancelButton"));
            Assert.All(host.Find<ListBox>("ModeSelector").Items.Cast<ListBoxItem>(), AssertMotion);
            var adapters = FindVisualChildren<CheckBox>(host.Find<ItemsControl>("AdapterList")).ToList();
            Assert.NotEmpty(adapters);
            Assert.All(adapters, AssertMotion);
        });
    }

    [Fact]
    public void Dialog_entry_motion_reaches_the_actual_window_and_its_actions_without_showing_it()
    {
        WithDialogResources(ThemeMode.Dark, "zh-CN", () =>
        {
            // WPF 隐式样式按精确类型查找；只检查 Window 资源存在并不能证明派生窗口已接入。
            var dialog = new UpdateWindow("2.0", "", "https://example.org/");
            try
            {
                Assert.True(InteractionMotion.GetAnimateOnLoaded(dialog));
                var content = Assert.IsAssignableFrom<FrameworkElement>(dialog.Content);
                dialog.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Assert.Equal(1, content.Opacity);
                Assert.True(content.RenderTransform.Value.IsIdentity);
                var actions = FindVisualChildren<Button>(content).ToList();
                Assert.NotEmpty(actions);
                Assert.All(actions, button => Assert.True(InteractionMotion.GetIsEnabled(button)));
            }
            finally { dialog.Close(); }
        });
    }

    [Fact]
    public void Rapid_page_changes_keep_the_latest_content_and_do_not_leave_the_home_action_obscured()
    {
        _wpf.Run(() =>
        {
            using var host = HomeHost("1000x563", "dark", "zh-CN");
            var presenter = Assert.Single(FindVisualChildren<AnimatedContentControl>(host.Root));
            Assert.Equal(Visibility.Collapsed, presenter.Visibility);
            var first = new AboutPage();
            var last = new EulaPage();
            host.Stub.CurrentPage = first;
            host.Stub.CurrentPage = null;
            host.Stub.CurrentPage = last;
            host.Layout();

            Assert.Same(last, presenter.Content);
            Assert.Null(first.Parent);
            Assert.Equal(Visibility.Visible, presenter.Visibility);
            Assert.Equal(1, presenter.Opacity);
            Assert.True(presenter.RenderTransform.Value.IsIdentity);
            Assert.True(IsEffectivelyVisible(last, host.Root));
            host.Stub.CurrentPage = null;
            host.Layout();
            Assert.True(BindingOperations.IsDataBound(presenter, ContentControl.ContentProperty));
            Assert.Null(presenter.Content);
            Assert.Equal(Visibility.Collapsed, presenter.Visibility);
            AssertHittable(host.Find<Button>("StartButton"), host.Root);
        });
    }
}
