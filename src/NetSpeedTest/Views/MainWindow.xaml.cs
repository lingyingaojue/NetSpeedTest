using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.ViewModels;

namespace NetSpeedTest.Views;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private bool _isReallyClosing;
    private MainViewModel? _subscribedViewModel;

    public MainWindow()
    {
        InitializeComponent();
        SetupTray();

        DataContextChanged += OnDataContextChanged;
        ThemeService.ThemeChanged += ApplyChartPalette;
        Closed += (_, _) =>
        {
            ThemeService.ThemeChanged -= ApplyChartPalette;
            if (_subscribedViewModel is not null)
                _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        };

        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            // 高 DPI 或宽屏下分别约束两轴，不能按宽度重算已受限的高度。
            MinWidth = Math.Min(MinWidth, area.Width);
            MinHeight = Math.Min(MinHeight, area.Height);
            Width = Math.Clamp(area.Width * 0.95, MinWidth, Width);
            Height = Math.Clamp(area.Height * 0.95, MinHeight, Height);
            if (Width < 1000) CompactNavigation.IsChecked = true;
            Left = (area.Width - Width) / 2 + area.Left;
            Top = (area.Height - Height) / 2 + area.Top;
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_subscribedViewModel is not null)
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribedViewModel = DataContext as MainViewModel;
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.TestCompletedNotify += (t, m) => TrayIcon.ShowBalloon(t, m);
            _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
        }
        ApplyChartPalette();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(MainViewModel.IsTesting) or nameof(MainViewModel.CurrentPage))) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            UIElement active = _subscribedViewModel?.IsTesting == true ? LiveView : LaunchView;
            if (active.IsVisible)
                InteractionMotion.FadeSlideIn(active, 8);
        }));
    }

    private void CompactNavigation_Changed(object sender, RoutedEventArgs e)
    {
        var target = CompactNavigation.IsChecked == true ? 64 : 208;
        if (!IsVisible)
        {
            NavigationPane.Width = target;
            return;
        }

        InteractionMotion.AnimateWidth(NavigationPane, target, TimeSpan.FromMilliseconds(200));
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
            isTesting: () => CanCancelFromTray(DataContext as MainViewModel));

        // 语言切换后托盘菜单要跟着换文案：标签来自 LocalizationService。
        LocalizationService.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => LocalizationService.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged() => TrayIcon.RebuildMenu();

    internal static bool CanCancelFromTray(MainViewModel? vm) => vm?.IsBusy == true;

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

    private void ApplyChartPalette()
    {
        if (DataContext is not MainViewModel vm) return;
        Color Resolve(string key) => ((SolidColorBrush)FindResource(key)).Color;
        vm.ApplyChartPalette(Resolve("DownloadChartStroke"), Resolve("UploadChartStroke"), Resolve("TextMutedBrush"));
    }

    public void SetChartFocus(TestMode? mode) => LiveView.SetChartFocus(mode);
}
