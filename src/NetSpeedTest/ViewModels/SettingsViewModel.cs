using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Storage;
using System.Collections.ObjectModel;
using System.Windows;

namespace NetSpeedTest.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly SpeedTestOptions _options;
    private readonly WebServerService _webServer;
    private readonly SettingsStore _settingsStore;
    private bool _suppressThemeIndex;
    private bool _suppressCategoryIndex;
    private bool _suppressLanguageIndex;

    [ObservableProperty] private int _threadCount;
    [ObservableProperty] private int _testTimeoutSec;
    [ObservableProperty] private int _averageDelaySec;
    [ObservableProperty] private double _rateWindowSec;
    [ObservableProperty] private int _nicPollIntervalMs;
    [ObservableProperty] private int _threadRampUpMs;
    [ObservableProperty] private int _latencyPollIntervalMs;
    [ObservableProperty] private string _jitterTargetHost;
    [ObservableProperty] private int _jitterPollIntervalMs;
    [ObservableProperty] private string _packetLossTargetHost;
    [ObservableProperty] private int _packetLossPollIntervalMs;
    [ObservableProperty] private bool _compensationEnabled;
    [ObservableProperty] private double _compensationThreshold;
    [ObservableProperty] private int _compensationConfirmSec;
    [ObservableProperty] private bool _adaptiveThreadsEnabled;

    [ObservableProperty] private bool _includeVirtualAdapters;

    [ObservableProperty] private int _selectedCategoryIndex;

    [ObservableProperty] private ObservableCollection<string> _categories = new();

    [ObservableProperty] private ObservableCollection<string> _themeOptions = new();

    [ObservableProperty] private ObservableCollection<string> _languageOptions = new();

    [ObservableProperty] private int _languageIndex;

    [ObservableProperty] private int _themeIndex;

    [ObservableProperty] private string _adStatusText = "";
    [ObservableProperty] private string _adSponsorName = "";

    [ObservableProperty] private bool _webServerEnabled;
    [ObservableProperty] private string _webServerStatusText = "";






    partial void OnSelectedCategoryIndexChanged(int value)
    {
        if (_suppressCategoryIndex) return;
    }
    partial void OnLanguageIndexChanged(int value)
    {
        if (_suppressLanguageIndex) return;
        if (value < 0 || value > 1) return;

        var target = value == 0 ? LanguageMode.ZhCN : LanguageMode.EnUS;
        if (LocalizationService.Current == target) return;

        Logger.Log($"LanguageIndex changed to {value}");
        LocalizationService.Apply(target);
    }
    partial void OnThemeIndexChanged(int value)
    {
        if (_suppressThemeIndex) return;
        ThemeService.Apply(value == 0 ? ThemeMode.Dark : ThemeMode.Light);
    }
    private void RefreshCategories()
    {
        var current = SelectedCategoryIndex;
        _suppressCategoryIndex = true;
        var items = new[]
        {
            LocalizationService.Get("Set_Cat_Params"),
            LocalizationService.Get("Set_Cat_Network"),
            LocalizationService.Get("Set_Cat_Comp"),
            LocalizationService.Get("Set_Cat_Ads"),
            LocalizationService.Get("Set_Cat_Appearance"),
        };
        if (Categories.Count == items.Length)
        {
            for (int i = 0; i < items.Length; i++) Categories[i] = items[i];
        }
        else
        {
            Categories = new ObservableCollection<string>(items);
        }
        SelectedCategoryIndex = current;
        _suppressCategoryIndex = false;
    }

    private void RefreshOptions()
    {
        var currentTheme = ThemeIndex;
        var currentLanguageIndex = LanguageIndex is 0 or 1
            ? LanguageIndex
            : (LocalizationService.Current == LanguageMode.ZhCN ? 0 : 1);

        _suppressThemeIndex = true;
        _suppressLanguageIndex = true;

        var themes = new[]
        {
            LocalizationService.Get("Theme_Dark"),
            LocalizationService.Get("Theme_Light")
        };

        if (ThemeOptions.Count == themes.Length)
        {
            ThemeOptions[0] = themes[0];
            ThemeOptions[1] = themes[1];
        }
        else
        {
            ThemeOptions = new ObservableCollection<string>(themes);
        }

        ThemeIndex = currentTheme;

        // 语言名称固定，不需要在每次语言切换时重建集合。
        if (LanguageOptions.Count != 2)
        {
            LanguageOptions = new ObservableCollection<string>
            {
                "简体中文",
                "English"
            };
        }

        LanguageIndex = currentLanguageIndex;

        _suppressThemeIndex = false;
        _suppressLanguageIndex = false;
    }
    public SettingsViewModel(SpeedTestOptions options, Microsoft.Extensions.Configuration.IConfiguration config, WebServerService webServer, SettingsStore settingsStore)
    {
        _options = options;
        _webServer = webServer;
        _settingsStore = settingsStore;
        RefreshCategories();
        RefreshOptions();
        LocalizationService.LanguageChanged += RefreshCategories;
        LocalizationService.LanguageChanged += RefreshOptions;
        AdSponsorName = config.GetSection("Advertising")["SponsorName"] ?? "暂无";
        // BUG-CLAMP-003：加载落盘配置时也过一遍统一边界（仅内存钳制、不改文件），避免旧越界值（如 testTimeoutSec=5）
        // 直接显示到口径已收紧的滑块上，造成文本框与滑块端点不一致；下次保存自然收敛。
        ThreadCount = Math.Clamp(options.ThreadCount, SpeedOptionLimits.ThreadCountMin, SpeedOptionLimits.ThreadCountMax);
        TestTimeoutSec = Math.Clamp(options.TestTimeoutSec, SpeedOptionLimits.TestTimeoutSecMin, SpeedOptionLimits.TestTimeoutSecMax);
        AverageDelaySec = options.AverageDelaySec;
        RateWindowSec = options.RateWindowSec;
        NicPollIntervalMs = options.NicPollIntervalMs;
        ThreadRampUpMs = Math.Clamp(options.ThreadRampUpMs, SpeedOptionLimits.ThreadRampUpMsMin, SpeedOptionLimits.ThreadRampUpMsMax);
        LatencyPollIntervalMs = options.LatencyPollIntervalMs;
        JitterTargetHost = options.JitterTargetHost;
        JitterPollIntervalMs = options.JitterPollIntervalMs;
        PacketLossTargetHost = options.PacketLossTargetHost;
        PacketLossPollIntervalMs = options.PacketLossPollIntervalMs;
        CompensationEnabled = options.CompensationEnabled;
        CompensationThreshold = options.CompensationThreshold;
        CompensationConfirmSec = options.CompensationConfirmSec;
        AdaptiveThreadsEnabled = options.AdaptiveThreadsEnabled;
        IncludeVirtualAdapters = options.IncludeVirtualAdapters;
        ThemeIndex = ThemeService.Current == ThemeMode.Dark ? 0 : 1;
        LanguageIndex = LocalizationService.Current == LanguageMode.ZhCN ? 0 : 1;
        RefreshAdStatus();
        WebServerEnabled = _webServer.Enabled;
        RefreshWebStatus();
    }


    private void RefreshWebStatus()
    {
        WebServerStatusText = _webServer.Enabled ? $"运行中 · http://127.0.0.1:{_webServer.CurrentPort}" : "未启动";
    }
    private void RefreshAdStatus()
    {
        var days = Helpers.AdManager.RemainingDays();
        AdStatusText = days.HasValue ? $"广告已关闭，剩余 {days.Value} 天" : "广告当前展示中";
    }

    [RelayCommand]
    private void CloseAd()
    {
        Helpers.AdManager.CloseAdFor7Days();
        RefreshAdStatus();
    }

    [RelayCommand]
    private void Save()
    {
        var error = SaveSpeedOptions(_options, _settingsStore);
        if (error != null)
        {
            MessageBox.Show(LocalizationService.Get(error), "NetSpeedTest", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ThemeService.Save(ThemeIndex == 0 ? ThemeMode.Dark : ThemeMode.Light);
        var languageMode = LanguageIndex switch
        {
            0 => LanguageMode.ZhCN,
            1 => LanguageMode.EnUS,
            _ => LocalizationService.Current
        };
        LocalizationService.Save(languageMode);
        _webServer.SetEnabled(WebServerEnabled);
        _webServer.SaveEnabled(WebServerEnabled);

        MessageBox.Show(LocalizationService.Get("Set_Saved"), "NetSpeedTest", MessageBoxButton.OK, MessageBoxImage.Information);
        CloseWindow();
    }

    internal string? SaveSpeedOptions(SpeedTestOptions current, SettingsStore store)
    {
        var candidate = new SpeedTestOptions
        {
            ThreadCount = ThreadCount, TestTimeoutSec = TestTimeoutSec, AverageDelaySec = AverageDelaySec,
            RateWindowSec = RateWindowSec, NicPollIntervalMs = NicPollIntervalMs, ThreadRampUpMs = ThreadRampUpMs,
            LatencyPollIntervalMs = LatencyPollIntervalMs, JitterTargetHost = JitterTargetHost,
            JitterPollIntervalMs = JitterPollIntervalMs, PacketLossTargetHost = PacketLossTargetHost,
            PacketLossPollIntervalMs = PacketLossPollIntervalMs, CompensationEnabled = CompensationEnabled,
            CompensationThreshold = CompensationThreshold, CompensationConfirmSec = CompensationConfirmSec,
            AdaptiveThreadsEnabled = AdaptiveThreadsEnabled, IncludeVirtualAdapters = IncludeVirtualAdapters,
            CompensationExtraThreads = current.CompensationExtraThreads, AdaptiveStartThreads = current.AdaptiveStartThreads
        };
        SpeedSettingsPolicy.Clamp(candidate);
        if (SpeedSettingsPolicy.Validate(candidate) != null) return "Set_InvalidDuration";
        return store.SaveAndPublish(candidate, current) ? null : "Set_SaveFailed";
    }

    [RelayCommand]
    private void Cancel()
    {
        CloseWindow();
    }


    public event Action? CloseRequested;

    private void CloseWindow()
    {
        LocalizationService.LanguageChanged -= RefreshCategories;
        LocalizationService.LanguageChanged -= RefreshOptions;
        CloseRequested?.Invoke();
    }
}
