using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using NetSpeedTest.Services;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;
using WpfButton = Wpf.Ui.Controls.Button;

namespace NetSpeedTest.Tests;

/// <summary>
/// WPF UI 主题底座集成测试：
/// - 纯映射/磁盘回退测试不创建 WPF Application，不触碰 %LOCALAPPDATA%\NetSpeedTest；
/// - 运行时测试在独立 STA 线程上创建一个真实 WPF Application，并按 App.xaml 的结构合并
///   WPF UI 官方主题/控件字典与 NST Styles.xaml，实际加载资源并反复切换主题。
/// </summary>
public class ThemeIntegrationTests : IClassFixture<WpfThemeStaFixture>
{
    private readonly WpfThemeStaFixture _wpf;

    public ThemeIntegrationTests(WpfThemeStaFixture wpf) => _wpf = wpf;

    private static readonly Color DarkBrandAccent = Color.FromRgb(0x4C, 0xC2, 0xFF);
    private static readonly Color LightBrandAccent = Color.FromRgb(0x00, 0x67, 0xB8);

    [Theory]
    [InlineData(ThemeMode.Dark, ApplicationTheme.Dark, 0x4C, 0xC2, 0xFF)]
    [InlineData(ThemeMode.Light, ApplicationTheme.Light, 0x00, 0x67, 0xB8)]
    public void Theme_mode_maps_to_official_wpf_ui_theme_and_brand_accent(
        ThemeMode mode, ApplicationTheme expectedTheme, int r, int g, int b)
    {
        Assert.Equal(expectedTheme, ThemeService.MapToWpfUiTheme(mode));
        Assert.Equal(Color.FromRgb((byte)r, (byte)g, (byte)b), ThemeService.MapToBrandAccent(mode));
    }

    [Fact]
    public void App_xaml_merges_wpf_ui_dark_theme_and_controls_then_nst_styles_last()
    {
        var xaml = ReadmeAssertions.ReadSourceFile(Path.Combine("src", "NetSpeedTest", "App.xaml"));
        var document = XDocument.Parse(xaml);
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace ui = "http://schemas.lepo.co/wpfui/2022/xaml";

        var application = Assert.IsType<XElement>(document.Root);
        Assert.Equal(wpf + "Application", application.Name);
        Assert.Equal("OnExplicitShutdown", (string?)application.Attribute("ShutdownMode"));

        var resources = application.Element(wpf + "Application.Resources");
        var rootDictionary = Assert.IsType<XElement>(resources?.Element(wpf + "ResourceDictionary"));
        var merged = Assert.IsType<XElement>(rootDictionary.Element(wpf + "ResourceDictionary.MergedDictionaries"));
        var entries = merged.Elements().ToList();

        // 合并顺序就是优先级：WPF UI 官方主题 → WPF UI 控件 → NST 旧样式（最后合并、优先命中）。
        Assert.Equal(3, entries.Count);
        Assert.Equal(ui + "ThemesDictionary", entries[0].Name);
        Assert.Equal("Dark", (string?)entries[0].Attribute("Theme"));
        Assert.Equal(ui + "ControlsDictionary", entries[1].Name);
        Assert.Equal(wpf + "ResourceDictionary", entries[2].Name);
        Assert.Equal("Resources/Styles.xaml", (string?)entries[2].Attribute("Source"));
    }

    [Theory]
    [InlineData(null)] // 文件不存在
    [InlineData("")] // 空文件
    [InlineData("   \r\n\t")] // 只有空白
    [InlineData("{}")] // 缺少 Theme
    [InlineData("{\"Theme\":null}")]
    [InlineData("{\"Theme\":123}")] // 非字符串
    [InlineData("{\"Theme\":\"Blue\"}")] // 未知值
    [InlineData("{\"Theme\":\"light\"}")] // 既有实现只认 nameof(Light)，大小写敏感
    [InlineData("{\"theme\":\"Light\"}")] // 既有实现属性名大小写敏感
    [InlineData("{ not json")] // 损坏 JSON
    [InlineData("[]")] // 根不是对象
    [InlineData("\"Light\"")] // 根是字符串
    public void LoadSavedTheme_falls_back_to_dark_for_missing_unknown_or_damaged_file(string? content)
    {
        using var temp = TestPaths.CreateTempDirectory("nst-theme-load-");
        var path = Path.Combine(temp.Path, "theme.json");
        if (content is not null) File.WriteAllText(path, content, new UTF8Encoding(false));

        Assert.Equal(ThemeMode.Dark, ThemeService.LoadSavedTheme(path));
    }

    [Fact]
    public void Save_writes_existing_theme_json_format_to_injected_directory_and_reads_back()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-theme-save-");
        var paths = new AppPaths(Path.Combine(temp.Path, "isolated-data"));
        var tempRoot = Path.GetFullPath(temp.Path) + Path.DirectorySeparatorChar;

        foreach (var (mode, literal) in new[] { (ThemeMode.Dark, "Dark"), (ThemeMode.Light, "Light") })
        {
            ThemeService.Save(mode, paths);

            Assert.True(File.Exists(paths.ThemePath), "注入目录中应生成 theme.json");
            Assert.StartsWith(tempRoot, Path.GetFullPath(paths.ThemePath), StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(Path.Combine("isolated-data", "theme.json"), paths.ThemePath, StringComparison.OrdinalIgnoreCase);

            // 保持原格式：无 BOM、单字段 {"Theme":"Dark"|"Light"}。
            var bytes = File.ReadAllBytes(paths.ThemePath);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "theme.json 不应带 UTF-8 BOM");
            Assert.Equal("{\"Theme\":\"" + literal + "\"}", Encoding.UTF8.GetString(bytes));
            Assert.Equal(mode, ThemeService.LoadSavedTheme(paths.ThemePath));
            Assert.Empty(Directory.GetFiles(paths.RootDirectory, "*.tmp"));
        }
    }

    [Fact]
    public void Apply_cycles_dark_light_dark_with_real_wpf_ui_and_nst_resources_and_raises_ThemeChanged_last()
    {
        var sequence = new[]
        {
            ThemeMode.Dark, ThemeMode.Light, ThemeMode.Dark, ThemeMode.Light, ThemeMode.Dark
        };

        _wpf.Run(() =>
        {
            var app = _wpf.Application;
            var events = new List<ThemeEventSnapshot>();
            Action onThemeChanged = () => events.Add(new ThemeEventSnapshot(
                ThemeService.Current,
                ApplicationThemeManager.GetAppTheme(),
                (Color)app.Resources["SystemAccentColor"],
                ((SolidColorBrush)app.TryFindResource("ApplicationBackgroundBrush")).Color,
                ((SolidColorBrush)app.TryFindResource("BackgroundBrush")).Color,
                app.Resources.MergedDictionaries.Count,
                app.Resources.MergedDictionaries.Count(IsOfficialThemeDictionary),
                app.Resources.MergedDictionaries.Count(IsNstPaletteDictionary)));

            ThemeService.ThemeChanged += onThemeChanged;
            try
            {
                foreach (var mode in sequence)
                {
                    ThemeService.Apply(mode);
                    AssertAppliedState(app, mode);
                }
            }
            finally
            {
                ThemeService.ThemeChanged -= onThemeChanged;
            }

            // 每次切换只发一次事件；回调执行时 WPF UI 主题、品牌强调色、NST 色板均已就位。
            Assert.Equal(sequence.Length, events.Count);
            for (var i = 0; i < sequence.Length; i++)
            {
                var mode = sequence[i];
                var expected = Expected(mode);
                var snapshot = events[i];
                Assert.Equal(mode, snapshot.Current);
                Assert.Equal(expected.WpfTheme, snapshot.WpfTheme);
                Assert.Equal(expected.Accent, snapshot.SystemAccent);
                Assert.Equal(expected.WpfBackground, snapshot.WpfBackground);
                Assert.Equal(expected.NstBackground, snapshot.NstBackground);
                Assert.Equal(4, snapshot.MergedCount);
                Assert.Equal(1, snapshot.OfficialThemeCount);
                Assert.Equal(1, snapshot.NstPaletteCount);
            }

            Assert.Equal(ThemeMode.Dark, ThemeService.Current);
        });
    }

    [Fact]
    public void Saved_light_and_dark_theme_round_trip_from_temp_directory_into_real_resources()
    {
        using var temp = TestPaths.CreateTempDirectory("nst-theme-apply-");
        var paths = new AppPaths(Path.Combine(temp.Path, "data"));

        _wpf.Run(() =>
        {
            var app = _wpf.Application;
            ThemeService.Apply(ThemeMode.Dark);
            AssertAppliedState(app, ThemeMode.Dark);

            ThemeService.Save(ThemeMode.Light, paths);
            ThemeService.ApplySavedTheme(paths, app.Resources.MergedDictionaries);
            Assert.Equal(ThemeMode.Light, ThemeService.Current);
            AssertAppliedState(app, ThemeMode.Light);

            ThemeService.Save(ThemeMode.Dark, paths);
            ThemeService.ApplySavedTheme(paths, app.Resources.MergedDictionaries);
            Assert.Equal(ThemeMode.Dark, ThemeService.Current);
            AssertAppliedState(app, ThemeMode.Dark);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{\"Theme\":\"Blue\"}")]
    [InlineData("{ not json")]
    public void ApplySavedTheme_falls_back_to_dark_for_missing_unknown_or_damaged_file(string? content)
    {
        using var temp = TestPaths.CreateTempDirectory("nst-theme-fallback-");
        var paths = new AppPaths(Path.Combine(temp.Path, "data"));
        if (content is not null)
        {
            Directory.CreateDirectory(paths.RootDirectory);
            File.WriteAllText(paths.ThemePath, content, new UTF8Encoding(false));
        }

        _wpf.Run(() =>
        {
            var app = _wpf.Application;
            // 先切到浅色，确保回退结果确实由读取逻辑重新应用，而不是停留在初始深色。
            ThemeService.Apply(ThemeMode.Light);
            AssertAppliedState(app, ThemeMode.Light);

            ThemeService.ApplySavedTheme(paths, app.Resources.MergedDictionaries);

            Assert.Equal(ThemeMode.Dark, ThemeService.Current);
            AssertAppliedState(app, ThemeMode.Dark);
        });
    }

    [Fact]
    public void Apply_with_null_injected_dictionaries_is_safe_and_does_not_raise_ThemeChanged()
    {
        var raised = 0;
        Action handler = () => raised++;
        ThemeService.ThemeChanged += handler;
        try
        {
            // 等价于 Application.Current == null 的分支：只记录当前模式并安全返回。
            var exception = Record.Exception(() => ThemeService.Apply(ThemeMode.Light, dictionaries: null));
            Assert.Null(exception);
            Assert.Equal(ThemeMode.Light, ThemeService.Current);
            Assert.Equal(0, raised);
        }
        finally
        {
            ThemeService.ThemeChanged -= handler;
            _wpf.Run(() => ThemeService.Apply(ThemeMode.Dark));
        }
    }

    private static ThemeExpectation Expected(ThemeMode mode) => mode == ThemeMode.Dark
        ? new ThemeExpectation(
            WpfTheme: ApplicationTheme.Dark,
            Accent: DarkBrandAccent,
            WpfBackground: Color.FromRgb(0x20, 0x20, 0x20), // WPF UI Dark.xaml ApplicationBackgroundColor #FF202020
            WpfForeground: Color.FromRgb(0xFF, 0xFF, 0xFF), // WPF UI Dark.xaml TextFillColorPrimary #FFFFFF
            NstBackground: Color.FromRgb(0x1C, 0x1C, 0x1E), // NST Dark.xaml BackgroundBrush #1C1C1E
            NstTextPrimary: Color.FromRgb(0xF5, 0xF5, 0xF7)) // NST Dark.xaml TextPrimaryBrush #F5F5F7
        : new ThemeExpectation(
            WpfTheme: ApplicationTheme.Light,
            Accent: LightBrandAccent,
            WpfBackground: Color.FromRgb(0xFA, 0xFA, 0xFA), // WPF UI Light.xaml ApplicationBackgroundColor #FFFAFAFA
            WpfForeground: Color.FromArgb(0xE4, 0x00, 0x00, 0x00), // WPF UI Light.xaml TextFillColorPrimary #E4000000
            NstBackground: Color.FromRgb(0xF3, 0xF3, 0xF7), // NST Light.xaml BackgroundBrush #F3F3F7
            NstTextPrimary: Color.FromRgb(0x1A, 0x1A, 0x1E)); // NST Light.xaml TextPrimaryBrush #1A1A1E

    private static void AssertAppliedState(Application app, ThemeMode mode)
    {
        var expected = Expected(mode);
        var dictionaries = app.Resources.MergedDictionaries;

        // 反复切换不累加字典：4 个顶层字典 = NST 当前色板 + 唯一 WPF UI 主题 + WPF UI 控件 + NST 旧样式。
        Assert.Equal(4, dictionaries.Count);
        Assert.True(IsNstPaletteDictionary(dictionaries[0]), $"dictionaries[0] 应为 NST 色板，实际 {dictionaries[0].Source}");
        Assert.True(IsOfficialThemeDictionary(dictionaries[1]), $"dictionaries[1] 应为 WPF UI 官方主题，实际 {dictionaries[1].Source}");
        Assert.True(IsOfficialControlsDictionary(dictionaries[2]), $"dictionaries[2] 应为 WPF UI 控件资源，实际 {dictionaries[2].Source}");
        Assert.True(IsNstStylesDictionary(dictionaries[3]), $"dictionaries[3] 应为 NST Styles.xaml，实际 {dictionaries[3].Source}");
        Assert.Equal(1, dictionaries.Count(IsOfficialThemeDictionary));
        Assert.Equal(1, dictionaries.Count(IsNstPaletteDictionary));
        Assert.Equal(1, CountOfficialThemeDictionariesIncludingNested(dictionaries));

        var themeFile = expected.WpfTheme == ApplicationTheme.Dark ? "Dark.xaml" : "Light.xaml";
        var officialUri = dictionaries[1].Source!.OriginalString;
        Assert.EndsWith("/Wpf.Ui;component/Resources/Theme/" + themeFile, officialUri, StringComparison.OrdinalIgnoreCase);
        var nstUri = dictionaries[0].Source!.OriginalString;
        Assert.EndsWith("/Themes/" + themeFile, nstUri, StringComparison.OrdinalIgnoreCase);

        // WPF UI 官方主题确实已加载并生效。
        Assert.Equal(expected.WpfTheme, ApplicationThemeManager.GetAppTheme());
        AssertBrushColor(app, "ApplicationBackgroundBrush", expected.WpfBackground);
        AssertBrushColor(app, "TextFillColorPrimaryBrush", expected.WpfForeground);

        // WPF UI 官方控件样式已加载；NST 隐式 Button 样式仍是最后一次合并的 Styles.xaml 中的实例。
        var wpfButtonStyle = Assert.IsType<Style>(app.TryFindResource(typeof(WpfButton)));
        Assert.Equal(typeof(WpfButton), wpfButtonStyle.TargetType);
        var nstStyles = dictionaries[3];
        var nstButtonStyle = Assert.IsType<Style>(nstStyles[typeof(Button)]);
        Assert.Same(nstButtonStyle, app.TryFindResource(typeof(Button)));
        Assert.Equal(typeof(Button), nstButtonStyle.TargetType);
        Assert.NotSame(wpfButtonStyle, nstButtonStyle);
        Assert.Contains(nstButtonStyle.Setters.OfType<Setter>(),
            setter => setter.Property == Control.FontSizeProperty && Equals(setter.Value, 13.0));

        // NST Styles.xaml 中每个键（隐式样式按类型键）仍优先解析回 NST 自己的对象。
        var nstKeys = nstStyles.Keys.Cast<object>().ToList();
        // 源代码共 24 个样式键：15 个隐式样式（按类型为键）+ 9 个显式 x:Key；少一个都说明旧样式被误删或未加载。
        Assert.Equal(24, nstKeys.Count);
        foreach (var key in nstKeys)
        {
            Assert.Same(nstStyles[key], app.TryFindResource(key));
        }

        // 品牌强调：WPF UI 的系统强调色/画刷与 NST 自有 AccentBrush 均为同一品牌蓝。
        Assert.Equal(expected.Accent, (Color)app.Resources["SystemAccentColor"]);
        Assert.Equal(expected.Accent, ApplicationAccentColorManager.SystemAccent);
        Assert.Equal(expected.Accent, Assert.IsType<SolidColorBrush>(ApplicationAccentColorManager.SystemAccentBrush).Color);
        Assert.Equal(expected.Accent, ((SolidColorBrush)app.Resources["SystemAccentBrush"]).Color);
        var wpfAccentFill = Assert.IsType<SolidColorBrush>(app.TryFindResource("AccentFillColorDefaultBrush"));
        Assert.Equal(0xFF, wpfAccentFill.Color.A);
        Assert.NotEqual(Colors.Transparent, wpfAccentFill.Color);

        // NST 自有色板：当前模式的关键颜色全部解析为对应色值，无旧主题残留。
        AssertBrushColor(app, "AccentBrush", expected.Accent);
        AssertBrushColor(app, "BackgroundBrush", expected.NstBackground);
        AssertBrushColor(app, "TextPrimaryBrush", expected.NstTextPrimary);
    }

    private static void AssertBrushColor(Application app, string key, Color expected)
    {
        var brush = app.TryFindResource(key) as SolidColorBrush;
        Assert.True(brush is not null, $"资源 {key} 应解析为 SolidColorBrush，实际 {app.TryFindResource(key)?.GetType().Name ?? "null"}");
        Assert.Equal(expected, brush!.Color);
    }

    private static bool IsOfficialThemeDictionary(ResourceDictionary dictionary)
        => dictionary.Source?.OriginalString.Contains("Wpf.Ui;component/Resources/Theme/", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsOfficialControlsDictionary(ResourceDictionary dictionary)
        => dictionary.Source?.OriginalString.Contains("Wpf.Ui;component/Resources/Wpf.Ui.xaml", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsNstPaletteDictionary(ResourceDictionary dictionary)
    {
        var source = dictionary.Source?.OriginalString ?? string.Empty;
        return source.Contains("/Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase)
            || source.Contains("/Themes/Light.xaml", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNstStylesDictionary(ResourceDictionary dictionary)
    {
        var source = dictionary.Source?.OriginalString ?? string.Empty;
        return source.Contains("/Resources/Styles.xaml", StringComparison.OrdinalIgnoreCase)
            && !source.Contains("Wpf.Ui;component", StringComparison.OrdinalIgnoreCase);
    }

    private static int CountOfficialThemeDictionariesIncludingNested(IEnumerable<ResourceDictionary> dictionaries)
    {
        var count = 0;
        foreach (var dictionary in dictionaries)
        {
            if (IsOfficialThemeDictionary(dictionary)) count++;
            count += CountOfficialThemeDictionariesIncludingNested(dictionary.MergedDictionaries);
        }
        return count;
    }

    private sealed record ThemeExpectation(
        ApplicationTheme WpfTheme,
        Color Accent,
        Color WpfBackground,
        Color WpfForeground,
        Color NstBackground,
        Color NstTextPrimary);

    private sealed record ThemeEventSnapshot(
        ThemeMode Current,
        ApplicationTheme WpfTheme,
        Color SystemAccent,
        Color WpfBackground,
        Color NstBackground,
        int MergedCount,
        int OfficialThemeCount,
        int NstPaletteCount);
}

/// <summary>
/// 不引用 STA fixture 的纯进程环境用例：在真实 <see cref="Application.Current"/> 为 null 时调用公开的
/// <see cref="ThemeService.Apply(ThemeMode)"/>，验证只记录模式、不抛异常、不触发 ThemeChanged。
/// </summary>
public class ThemeServiceWithoutApplicationTests
{
    [Fact]
    public void Apply_without_Application_Current_is_safe_and_does_not_raise_ThemeChanged()
    {
        Assert.Null(Application.Current);

        var raised = 0;
        Action handler = () => raised++;
        ThemeService.ThemeChanged += handler;
        try
        {
            var exception = Record.Exception(() => ThemeService.Apply(ThemeMode.Light));

            Assert.Null(exception);
            Assert.Equal(ThemeMode.Light, ThemeService.Current);
            Assert.Equal(0, raised);
        }
        finally
        {
            ThemeService.ThemeChanged -= handler;
            ThemeService.Apply(ThemeMode.Dark);
        }
    }
}

/// <summary>
/// 独立的 STA 线程 + 单个真实 WPF <see cref="Application"/>，只加载资源字典，不创建窗口、不启动真实 App、不调用数据库。
/// 其资源树与 App.xaml 保持一致：WPF UI ThemesDictionary(Dark) → ControlsDictionary → NST Resources/Styles.xaml。
/// </summary>
public sealed class WpfThemeStaFixture : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private Dispatcher? _dispatcher;
    private Application? _application;
    private Exception? _startupFailure;
    private bool _disposed;

    public WpfThemeStaFixture()
    {
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "NetSpeedTest.ThemeIntegrationTests.STA"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();

        if (!_ready.Wait(TimeSpan.FromSeconds(60)))
        {
            throw new TimeoutException("WPF STA 测试线程在 60 秒内未完成资源字典加载。");
        }
        if (_startupFailure is not null)
        {
            throw new InvalidOperationException("WPF STA 测试线程初始化失败：" + _startupFailure.Message, _startupFailure);
        }
    }

    /// <summary>只能在 <see cref="Run{T}(Func{T})"/> 的 STA 线程回调内访问。</summary>
    public Application Application => _application ?? throw new InvalidOperationException("WPF Application 尚未初始化。");

    private void ThreadMain()
    {
        try
        {
            var app = new System.Windows.Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            var dictionaries = app.Resources.MergedDictionaries;
            dictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
            dictionaries.Add(new ControlsDictionary());
            dictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/NetSpeedTest;component/Resources/Styles.xaml", UriKind.Absolute)
            });

            _application = app;
            _dispatcher = Dispatcher.CurrentDispatcher;
        }
        catch (Exception ex)
        {
            _startupFailure = ex;
            _ready.Set();
            return;
        }

        _ready.Set();
        Dispatcher.Run();
    }

    public void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_disposed) throw new ObjectDisposedException(nameof(WpfThemeStaFixture));
        if (_startupFailure is not null) throw new InvalidOperationException("WPF STA 测试宿主初始化失败。", _startupFailure);
        var dispatcher = _dispatcher ?? throw new InvalidOperationException("WPF Dispatcher 尚未初始化。");
        dispatcher.Invoke(action);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            _dispatcher?.Invoke(() => _application?.Shutdown());
        }
        catch
        {
            // 清理尽力而为；下面的 Join / 静态状态复位仍会执行。
        }

        try
        {
            _dispatcher?.InvokeShutdown();
        }
        catch
        {
            // Dispatcher 可能已随 Application.Shutdown 关闭。
        }

        _thread.Join(TimeSpan.FromSeconds(10));
        _ready.Dispose();

        // WPF 的 Application.Shutdown 不会清空静态 Application.Current（且每 AppDomain 只允许创建一个 Application）。
        // 测试进程里的既有用例 UpdateCheckerTests 明确断言 Application.Current == null；这里只复位测试进程的
        // WPF 私有静态引用，使本套件不改变其他测试观察到的宿主状态，不涉及任何产品代码或磁盘数据。
        var appInstanceField = typeof(System.Windows.Application).GetField(
            "_appInstance", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.True(appInstanceField is not null, "未找到 WPF Application._appInstance；需要更新测试宿主的隔离清理。");
        appInstanceField!.SetValue(null, null);
    }
}
