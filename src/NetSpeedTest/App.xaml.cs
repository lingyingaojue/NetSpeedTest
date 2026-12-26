using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Contracts;
using NetSpeedTest.Services.Factories;
using NetSpeedTest.Storage;
using NetSpeedTest.ViewModels;
using NetSpeedTest.Views;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;

namespace NetSpeedTest;

/// <summary>
/// 应用程序入口，负责 DI 容器注册和初始化
/// </summary>
    public partial class App : Application
{
    private readonly ServiceProvider _serviceProvider;
    private readonly IConfiguration _configuration;
    private readonly StartupDataDirectoryResult? _startupDataDirectory;
    private bool _startupNoticeShown;

    public App()
    {
        _serviceProvider = null!;
        _configuration = null!;
        _startupDataDirectory = null;

        if (Environment.GetCommandLineArgs().Contains("--debug"))
            Logger.Enabled = true;

        // 启动数据目录容错：必须在任何 AppPaths.Default / 配置 / SQLite 服务使用之前完成决策并统一接管。
        // 默认目录真实可写 → 原地使用；默认不可写且原库健康 → 校验复制到程序旁便携副本后才切换；任何失败都不写标记、不切换。
        try
        {
            _startupDataDirectory = StartupDataDirectory.PrepareAndActivate();
            Logger.Log($"Startup data directory selected: {_startupDataDirectory.Kind} -> {_startupDataDirectory.RootDirectory}");
        }
        catch (Exception ex)
        {
            Logger.Log($"Startup data directory preparation failed: {ex}");
            var message = ex is StartupDataDirectoryException
                ? ex.Message
                : $"启动数据目录准备失败：{ex.Message}";
            System.Windows.MessageBox.Show(message, "启动错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            Environment.Exit(1);
        }

        var services = new ServiceCollection();

        // 用户数据与配置路径的唯一来源（P3）：数据库、四类配置、日志目录都从这里派生。
        var paths = AppPaths.Default;
        paths.EnsureLocalDataDirectory();

        // P1-4：构建配置之前先体检用户覆盖层。损坏文件改名备份后只用内嵌默认值，
        // 绝不因为一份坏 JSON 让整个进程在启动阶段崩掉。
        var settingsStatus = AppSettingsLoader.Prepare(paths.UserSettingsPath);
        if (settingsStatus == AppSettingsStatus.Corrupt)
            Logger.Log("User appsettings.json was corrupted and backed up; running on embedded defaults.");

        // 加载配置：内嵌默认配置（exe 自带）+ 用户自定义覆盖层
        var configBuilder = new ConfigurationBuilder();
        MemoryStream? embeddedMs = null;
        try
        {
            // 内嵌默认配置（WPF Resource → g.resources，经 pack:// 读取）
            var resUri = new Uri("pack://application:,,,/appsettings.json", UriKind.Absolute);
            var stream = System.Windows.Application.GetResourceStream(resUri)?.Stream;
            if (stream != null)
            {
                embeddedMs = new MemoryStream();
                stream.CopyTo(embeddedMs);
                embeddedMs.Position = 0;
                configBuilder.AddJsonStream(embeddedMs);
                stream.Dispose();
            }
        }
        catch (Exception ex) { Logger.Log($"Embedded config load failed: {ex.Message}"); }
        if (settingsStatus == AppSettingsStatus.Ok)
            configBuilder.AddJsonFile(paths.UserSettingsPath, optional: true, reloadOnChange: false);
        _configuration = configBuilder.Build();
        embeddedMs?.Dispose();
        var configuration = _configuration;

        // 全部 DI 注册集中在这里，单测可直接调用 ConfigureServices 用真实容器跑 ValidateOnBuild。
        ConfigureServices(services, paths, configuration);

        _serviceProvider = services.BuildServiceProvider();

        // 初始化 SQLite 数据库（自动建表）
        try
        {
            var dataService = _serviceProvider.GetRequiredService<DataService>();
            dataService.Initialize();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"数据库初始化失败: {ex.Message}", "启动错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            Environment.Exit(1);
        }
    }

    /// <summary>
    /// 组装应用的全部 DI 注册（P1-5）。
    /// 抽成静态方法是为了让单测能用**真实容器**跑 <c>ValidateOnBuild</c>，
    /// 而不必构造 <see cref="App"/>（它需要 WPF Application、注册表与窗口）。
    /// 注意：这里不解析任何服务，也不做数据库初始化——那些仍留在构造函数里。
    /// </summary>
    internal static void ConfigureServices(IServiceCollection services, AppPaths paths, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(configuration);

        // 用户数据与配置路径的唯一来源（P3）。
        services.AddSingleton(paths);
        services.AddSingleton<IConfiguration>(configuration);

        // 注册测速配置选项
        var speedOpts = new SpeedTestOptions();
        configuration.GetSection("SpeedTest").Bind(speedOpts);
        services.AddSingleton(speedOpts);

        // 注册 HttpClient（全局单例复用）
        services.AddSingleton<HttpClient>(sp =>
        {
            var handler = new System.Net.Http.SocketsHttpHandler
            {
                // F-05：禁止自动跟随重定向，避免通过 302 跳到内网地址绕过 SSRF 校验。
                AllowAutoRedirect = false,
                UseProxy = false,
                SslOptions = new System.Net.Security.SslClientAuthenticationOptions
                {
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13
                }
            };
            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(900)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(Helpers.AppVersion.UserAgent);
            return client;
        });

        // 注册服务
        services.AddSingleton<SettingsStore>();
        services.AddSingleton<WebSettingsStore>();
        // M6：显式传入数据库路径的工厂注册，DataService 不再自己拼用户目录。
        services.AddSingleton(_ => new DataService(paths.DatabasePath));
        services.AddSingleton(sp => new ProfileService($"Data Source={paths.DatabasePath}", configuration));
        services.AddTransient<SpeedTestService>();
        services.AddSingleton<WebServerService>();
        services.AddTransient<NetworkInfoService>();
        services.AddSingleton<NetworkMonitorService>();

        // P1-5：MainViewModel 通过工厂拿引擎与页面，不再持有 IServiceProvider。
        services.AddSingleton<ISpeedTestServiceFactory, SpeedTestServiceFactory>();
        services.AddSingleton<IPageFactory, PageFactory>();
        // P1-2：网页层通过 IAppHost 访问 UI 能力（实现就是 MainViewModel），
        // 因此 WebServerService 不再反向查找 ViewModel。
        services.AddSingleton<IAppHost>(sp => sp.GetRequiredService<MainViewModel>());

        // 注册 ViewModel
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<WebServerViewModel>();
        services.AddTransient<HistoryViewModel>();
        services.AddTransient<ProfileViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<MoreViewModel>();
    }

    /// <summary>
    /// 启动主窗口
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // F-22：注册全局异常处理，避免后台任务/UI 异常无声终止进程。
        RegisterGlobalExceptionHandlers();

        // 仅本次新建便携副本（首次回退）提示一次；已有便携标记的后续启动不再提示，也不重复探测/复制。
        if (!_startupNoticeShown && _startupDataDirectory is { ShouldNotifyUser: true, UserNotice: not null })
        {
            _startupNoticeShown = true;
            System.Windows.MessageBox.Show(_startupDataDirectory.UserNotice, "NetSpeedTest 数据目录提示",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
        }

        // 应用上次保存的主题
        ThemeService.ApplySavedTheme();
        LocalizationService.ApplySavedLanguage();

        // 检查 EULA 同意状态（注册表）
        bool eulaAccepted = false;
        try
        {
            using var eulaKey = Microsoft.Win32.Registry.CurrentUser
                .OpenSubKey(@"Software\NetSpeedTest");
            eulaAccepted = eulaKey?.GetValue("EulaAccepted") != null;
        }
        catch (Exception ex) { Logger.Log($"EULA registry check failed: {ex.Message}"); }

        if (!eulaAccepted)
        {
            var eula = new EulaWindow(isFirstLaunch: true);
            eula.ShowDialog();
            if (!eula.Agreed) { Shutdown(); return; }
            try
            {
                using var eulaKey = Microsoft.Win32.Registry.CurrentUser
                    .CreateSubKey(@"Software\NetSpeedTest");
                eulaKey?.SetValue("EulaAccepted", 1);
            }
        catch (Exception ex) { System.Windows.MessageBox.Show($"EULA 保存失败: {ex.Message}", "NetSpeedTest"); }
        }

        var mainViewModel = _serviceProvider.GetRequiredService<MainViewModel>();
        var mainWindow = new MainWindow
        {
            DataContext = mainViewModel
        };

        // 标题栏、窗口三键与圆角主题由 ui:FluentWindow / ui:TitleBar 自行处理，主窗口不再调用旧的 WindowHelper.ApplyWindowChrome。

        mainWindow.Show();

        // 启动内置 Web 服务器（如果上次已启用）
        _ = Task.Run(() =>
        {
            try { _serviceProvider.GetRequiredService<WebServerService>().ApplySavedState(); }
            catch (Exception ex) { Logger.Log($"ApplySavedState failed: {ex.Message}"); }
        });
        Application.Current.MainWindow = mainWindow;

        // 广告弹窗（设置页关闭广告 7 天内跳过；弹窗关闭不写抑制，抑制仅由设置页提供）
        try
        {
            if (Helpers.AdManager.ShouldShowAd())
            {
                var ad = new AdWindow(_configuration) { Owner = mainWindow };
                ad.Show();
            }
        }
        catch (Exception ex) { Logger.Log($"Ad window failed: {ex.Message}"); }

        // 启动自动检查更新（延迟 3s，避开广告窗；失败静默不打扰）
        var updConfig = _configuration;
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                await Task.Delay(3000);
                var (status, info) = await Helpers.UpdateChecker.CheckAsync(updConfig);
                if (status == Helpers.CheckStatus.HasUpdate && info != null
                    && !Application.Current.Windows.OfType<Views.UpdateWindow>().Any())
                {
                    var win = new Views.UpdateWindow(info.Version, info.Body, info.DownloadUrl)
                    {
                        Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w is Views.MainWindow)
                    };
                    win.Show();
                }
            }
            catch (Exception ex) { Logger.Log($"Auto update check failed: {ex.Message}"); }
        }), System.Windows.Threading.DispatcherPriority.Background);

        // 首次运行当前版本时显示更新日志
        try
        {
            var v = Assembly.GetEntryAssembly()?.GetName()?.Version;
            var currentVersion = $"{v?.Major ?? 0}.{v?.Minor ?? 0}.{v?.Build ?? 0}";
            using var vk = Microsoft.Win32.Registry.CurrentUser
                .OpenSubKey(@"Software\NetSpeedTest");
            var lastVersion = vk?.GetValue("LastVersion") as string ?? "0.0.0";
            if (currentVersion != lastVersion)
            {
                if (mainViewModel is ViewModels.MainViewModel mvm)
                    mvm.OpenAboutCommand.Execute(null);
                try
                {
                    using var wk = Microsoft.Win32.Registry.CurrentUser
                        .CreateSubKey(@"Software\NetSpeedTest");
                    wk?.SetValue("LastVersion", currentVersion);
                }
        catch (Exception ex) { Logger.Log($"Version registry write failed: {ex.Message}"); }
            }
        }
        catch (Exception ex) { System.Windows.MessageBox.Show($"版本检查失败: {ex.Message}", "NetSpeedTest"); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _serviceProvider.GetRequiredService<NetworkMonitorService>().Dispose(); } catch { }
        base.OnExit(e);
    }

    /// <summary>
    /// F-22：注册三类未处理异常处理。
    /// UI 线程异常记录后标记为已处理，避免单个回调异常直接终止应用；
    /// 后台线程与未观察任务异常只记录，不改变既有语义。
    /// </summary>
    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            LogFatal("[FATAL-UI]", args.Exception);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            LogFatal($"[FATAL-APPDOMAIN] terminating={args.IsTerminating}", ex);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogFatal("[FATAL-TASK]", args.Exception);
            // 已观察，避免升级为进程级失败。
            args.SetObserved();
        };
    }

    /// <summary>
    /// 崩溃级日志必须落盘，即使常规日志处于关闭状态。
    /// </summary>
    private static void LogFatal(string prefix, Exception? exception)
    {
        // Logger.Log 在 Enabled=false 时静默丢弃，崩溃信息不能丢。
        Logger.Enabled = true;
        Logger.Log($"{prefix} {exception}");
    }

    public T GetService<T>() where T : notnull => _serviceProvider.GetRequiredService<T>();
}
