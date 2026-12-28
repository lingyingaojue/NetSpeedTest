using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using NetSpeedTest.Storage;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace NetSpeedTest.Services;

public enum ThemeMode
{
    Dark,
    Light
}

/// <summary>
/// 主题服务：负责加载/切换深色与浅色主题，并持久化用户选择。
/// 仍是应用主题的唯一入口：同时驱动 WPF UI 官方主题/强调色与 NST 自有深/浅色色板。
/// </summary>
public static class ThemeService
{
    private static ThemeMode _current = ThemeMode.Dark;

    private static readonly Color DarkBrandAccent = Color.FromRgb(0x38, 0xBD, 0xF8);
    private static readonly Color LightBrandAccent = Color.FromRgb(0x03, 0x69, 0xA1);

    public static ThemeMode Current => _current;

    public static event Action? ThemeChanged;

    public static void ApplySavedTheme()
    {
        ApplySavedTheme(AppPaths.Default, Application.Current?.Resources.MergedDictionaries);
    }

    /// <summary>
    /// 从指定路径集合读取并应用主题（测试用隔离入口，不触碰默认用户目录）。
    /// </summary>
    internal static void ApplySavedTheme(AppPaths paths, Collection<ResourceDictionary>? dictionaries)
    {
        var mode = LoadSavedTheme(paths.ThemePath);
        Apply(mode, dictionaries);
    }

    public static void Apply(ThemeMode mode)
    {
        var app = Application.Current;
        Apply(mode, app?.Resources.MergedDictionaries);
    }

    /// <summary>
    /// 可注入资源字典集合的应用入口。生产代码由 <see cref="Apply(ThemeMode)"/> 传入
    /// <see cref="Application.Current"/> 的合并字典；测试在同一 STA 线程的真实 WPF Application 上调用。
    /// <paramref name="dictionaries"/> 为 null（应用尚未创建/已退出）时只记录当前模式并安全返回。
    /// </summary>
    internal static void Apply(ThemeMode mode, Collection<ResourceDictionary>? dictionaries)
    {
        _current = mode;
        if (dictionaries == null) return;

        ApplyWpfUiTheme(mode);

        // 移除旧的 NST 主题字典（不影响 WPF UI 的 Theme/<名称>.xaml）
        for (int i = dictionaries.Count - 1; i >= 0; i--)
        {
            var source = dictionaries[i].Source?.OriginalString ?? string.Empty;
            if (source.Contains("/Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                source.Contains("/Themes/Light.xaml", StringComparison.OrdinalIgnoreCase))
            {
                dictionaries.RemoveAt(i);
            }
        }

        // 显式限定程序集：生产入口是 NetSpeedTest，测试宿主入口是 testhost；两者都解析到 NST 自带的主题资源。
        var themeUri = mode == ThemeMode.Dark
            ? new Uri("pack://application:,,,/NetSpeedTest;component/Themes/Dark.xaml", UriKind.Absolute)
            : new Uri("pack://application:,,,/NetSpeedTest;component/Themes/Light.xaml", UriKind.Absolute);

        dictionaries.Insert(0, new ResourceDictionary { Source = themeUri });
        ThemeChanged?.Invoke();
    }

    /// <summary>NST 主题模式 → WPF UI 官方主题。</summary>
    internal static ApplicationTheme MapToWpfUiTheme(ThemeMode mode)
        => mode == ThemeMode.Dark ? ApplicationTheme.Dark : ApplicationTheme.Light;

    /// <summary>NST 品牌强调色（蓝）：深色 #38BDF8，浅色 #0369A1（Tidewrench 调色板）。</summary>
    internal static Color MapToBrandAccent(ThemeMode mode)
        => mode == ThemeMode.Dark ? DarkBrandAccent : LightBrandAccent;

    private static void ApplyWpfUiTheme(ThemeMode mode)
    {
        var theme = MapToWpfUiTheme(mode);

        // updateAccent:false —— 官方主题切换路径不主动使用系统强调色；随后由 NST 品牌蓝覆盖。
        // 注意：WPF UI 4.3.0 首次访问 UiApplication.Current.Resources 时可能先按系统强调色初始化，
        // 下面第二次 Apply 会把全部强调色资源覆盖为品牌蓝；自动测试断言最终解析值。
        // 本阶段主窗口仍是旧版自绘 Window，显式传 WindowBackdropType.None，避免给未迁移窗口请求 Mica/亚克力；
        // 下一轮主窗口改用 FluentWindow 后再由主窗口决定背景效果。
        ApplicationThemeManager.Apply(theme, WindowBackdropType.None, updateAccent: false);
        ApplicationAccentColorManager.Apply(MapToBrandAccent(mode), theme, systemGlassColor: false, systemAccentColor: false);
    }

    public static void Save(ThemeMode mode)
        => Save(mode, AppPaths.Default);

    /// <summary>保存到指定路径集合（测试用隔离入口）；格式仍为 {"Theme":"Dark"} 或 {"Theme":"Light"}。</summary>
    internal static void Save(ThemeMode mode, AppPaths paths)
    {
        try
        {
            paths.EnsureLocalDataDirectory();
            AtomicJsonFile.WriteAllTextAtomic(paths.ThemePath, JsonSerializer.Serialize(new { Theme = mode.ToString() }));
        }
        catch (Exception ex)
        {
            Logger.Log($"Theme save failed: {ex.Message}");
        }
    }

    /// <summary>读取主题选择；缺失、空白、未知值或损坏内容均按现有行为回退到深色。</summary>
    internal static ThemeMode LoadSavedTheme(string path)
    {
        try
        {
            var json = AtomicJsonFile.ReadAllTextWithRetry(path);
            if (string.IsNullOrWhiteSpace(json)) return ThemeMode.Dark;

            using var doc = JsonDocument.Parse(json);
            var theme = doc.RootElement.TryGetProperty("Theme", out var prop)
                ? prop.GetString()
                : null;

            return theme == nameof(ThemeMode.Light) ? ThemeMode.Light : ThemeMode.Dark;
        }
        catch (Exception ex)
        {
            Logger.Log($"Theme load failed: {ex.Message}");
            return ThemeMode.Dark;
        }
    }
}
