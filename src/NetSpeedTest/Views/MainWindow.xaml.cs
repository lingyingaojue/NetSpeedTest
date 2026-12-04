using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.ViewModels;

namespace NetSpeedTest.Views;

public partial class MainWindow : Window
{
    private bool _isReallyClosing;

    public MainWindow()
    {
        InitializeComponent();
        SetupTray();

        ThemeService.ThemeChanged += () =>
        {
            Dispatcher.Invoke(() => WindowHelper.ApplyWindowChrome(this));
        };

        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                vm.TestCompletedNotify += (t, m) => TrayIcon.ShowBalloon(t, m);
        };

        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            if (Width > area.Width * 0.95) { Width = area.Width * 0.92; }
            if (Height > area.Height * 0.95) { Height = area.Height * 0.92; }
            Height = Width * 9.0 / 16.0;
            if (Width != 1280) { MinWidth = Width * 0.8; MinHeight = Height * 0.8; }
            Left = (area.Width - Width) / 2 + area.Left;
            Top = (area.Height - Height) / 2 + area.Top;
        };

        StateChanged += OnStateChanged;
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            var area = SystemParameters.WorkArea;
            MaxHeight = area.Height + 8;
            MaxWidth = area.Width + 8;
        }
    }

    private void SetupTray()
    {
        TrayIcon.Init(this,
            onShow: ShowFromTray,
            menuFactory: () => TrayMenuFactory.Create(
                show: ShowFromTray,
                startDownload: () => InvokeTestCommand(TestMode.Download),
                startUpload: () => InvokeTestCommand(TestMode.Upload),
                startFull: () => InvokeTestCommand(TestMode.Full),
                cancel: InvokeCancelCommand,
                exit: ForceClose),
            isTesting: () => (DataContext as MainViewModel)?.IsTesting ?? false);

        // 语言切换后托盘菜单要跟着换文案：标签来自 LocalizationService。
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => LocalizationService.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged() => TrayIcon.RebuildMenu();

    private void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void InvokeTestCommand(TestMode mode)
    {
        Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();

            if (DataContext is not MainViewModel vm) return;
            var cmd = mode switch
            {
                TestMode.Upload => vm.StartUploadTestCommand,
                TestMode.Full => vm.StartFullTestCommand,
                _ => vm.StartDownloadTestCommand
            };
            if (cmd.CanExecute(null)) cmd.Execute(null);
        });
    }

    private void InvokeCancelCommand()
    {
        Dispatcher.Invoke(() =>
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();

            if (DataContext is not MainViewModel vm) return;
            if (vm.CancelTestCommand.CanExecute(null)) vm.CancelTestCommand.Execute(null);
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isReallyClosing && !Environment.HasShutdownStarted)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    public void ForceClose() { _isReallyClosing = true; Application.Current.Shutdown(); }

    public void ClosePage()
    {
        if (DataContext is MainViewModel vm && vm.ClosePageCommand.CanExecute(null))
            vm.ClosePageCommand.Execute(null);
    }

    private void OnHorizontalMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer sv)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    /// <summary>
    /// 按测速模式聚焦图表列：只测上传时收起下载列，只测下载时收起上传列，
    /// null（未测速/结束）恢复两侧等宽。
    /// </summary>
    public void SetChartFocus(TestMode? mode)
    {
        Dispatcher.Invoke(() =>
        {
            var dlTarget = mode == TestMode.Upload ? new GridLength(0, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);
            var ulTarget = mode == TestMode.Download ? new GridLength(0, GridUnitType.Star) : new GridLength(1, GridUnitType.Star);

            var anim = new GridLengthAnimation
            {
                Duration = TimeSpan.FromMilliseconds(300),
                From = DlCol.Width,
                To = dlTarget
            };
            DlCol.BeginAnimation(ColumnDefinition.WidthProperty, anim);

            anim = new GridLengthAnimation
            {
                Duration = TimeSpan.FromMilliseconds(300),
                From = UlCol.Width,
                To = ulTarget
            };
            UlCol.BeginAnimation(ColumnDefinition.WidthProperty, anim);
        });
    }

    // ===== 标题栏按钮 =====

    private void MinimizeBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeBtn_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
