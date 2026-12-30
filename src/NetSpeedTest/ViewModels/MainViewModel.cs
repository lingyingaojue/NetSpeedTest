using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Contracts;
using NetSpeedTest.Helpers;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace NetSpeedTest.ViewModels;

/// <summary>
/// 主测速页 ViewModel
/// </summary>
public partial class MainViewModel : ObservableObject, IAppHost
{
    private readonly ProfileService _profileService;
    private readonly DataService _dataService;
    private readonly NetworkInfoService _networkInfoService;
    private readonly ISpeedTestServiceFactory _speedTestFactory;
    private readonly IPageFactory _pageFactory;
    private readonly SpeedTestOptions _options;
    private readonly ConcurrentDictionary<string, NicQualityState> _nicQuality = new();
    private MultiNicMetricCallbacks? _multiNicMetricCallbacks;
    private readonly NetworkMonitorService _networkMonitorService;
    private readonly SemaphoreSlim _adapterRefreshGate = new(1, 1);
    private bool _pendingAdapterRefresh;
    private bool _suppressDefaultUrlSelection;
    private bool _adapterSelectionInitialized;
    private bool _profilesInitialized;
    private SelectionObserver<AdapterSelectionItem>? _adapterObserver;
    private SelectionObserver<UrlSelectionItem>? _urlObserver;
    // 只有准备阶段持有此令牌；运行中仍由 _cts / IsTesting 驱动，Web 状态语义不变。
    private CancellationTokenSource? _preparation;
    // 确认只属于一次命令，不能让后一次测速的 IsTesting 替已取消的请求确认成功。
    private sealed class ApiStart(CancellationToken token)
    {
        public CancellationToken Token { get; } = token;
        public TaskCompletionSource<WebTestStartOutcome> Confirmation { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Reject() => Confirmation.TrySetResult(WebTestStartOutcome.DidNotStart);
    }

    private ApiStart? _apiStart;

    /// <summary>
    /// 标记本次测速由 Web API 发起。
    /// </summary>
    internal void MarkApiInitiatedTest(CancellationToken token = default) => _apiStart = new(token);

    /// <summary>
    /// 清除 Web API 发起标记（启动失败时复位，避免影响用户手动测速）。
    /// </summary>
    internal void ClearApiInitiatedTest() => _apiStart = null;

    /// <summary>
    /// 读取并复位“API 发起”标记，保证只影响本次测速。
    /// </summary>
    internal bool ConsumeApiInitiatedTest()
    {
        var value = _apiStart != null;
        ClearApiInitiatedTest();
        return value;
    }

    /// <summary>
    /// 结果落库动作的可替换缝（仅测试用）。生产为 null 时走 <see cref="DataService.SaveResult"/>；
    /// 单元测试注入委托以截获落库，从而无需构造完整 VM、也不写真实 SQLite。
    /// </summary>
    internal Action<SpeedTestResult>? PersistHook;

    private CancellationTokenSource? _cts;
    private DispatcherTimer? _elapsedTimer;
    private EventHandler? _elapsedTickHandler;
    private volatile Stopwatch? _stopwatch;
    private SpeedTestResult? _lastResult;
    private List<SpeedTestResult>? _lastMultiNicResults;
    private TestMode? _currentTestMode;
    private int _startUrlCount;
    public event Action<string, string>? TestCompletedNotify;
    private readonly List<double> _lanLatencies = new();
    private readonly List<double> _wanLatencies = new();
    private readonly List<double> _jitterSamples = new();
    private readonly object _latencyLock = new();
    private long _packetLossSent;
    private long _packetLossReceived;
    private int _maxActiveThreadCount;
    private readonly Dictionary<string, ObservableCollection<ObservablePoint>> _downloadPointsByNic = new();
    private readonly Dictionary<string, ObservableCollection<ObservablePoint>> _uploadPointsByNic = new();

    [ObservableProperty]
    private bool _showDownloadMetrics = true;
    [ObservableProperty]
    private bool _showUploadMetrics = true;
    [ObservableProperty]
    private bool _showTotalMetrics = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartSelectedTestCommand))]
    private object? _currentPage;

    [RelayCommand]
    private void ClosePage()
    {
        CurrentPage = null;
        RefreshProfiles();
    }

    // ==================== 可绑定属性 ====================

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProfileError))]
    [NotifyCanExecuteChangedFor(nameof(StartSelectedTestCommand))]
    private TestMode _selectedMode = TestMode.Download;

    public bool IsBusy => IsTestStartPending || IsTesting;

    public int SelectedAdapterCount => AdapterSelectionItems.Count(item => item.IsSelected);

    public string? AdapterError => !_adapterSelectionInitialized || SelectedAdapterCount > 0 ? null
        : LocalizationService.Get(AdapterSelectionItems.Count == 0 ? "Launch_NoAdapters" : "Launch_SelectAdapter");

    public string? ProfileError
    {
        get
        {
            if (!_profilesInitialized) return null;
            if (SelectedProfile == null) return LocalizationService.Get("Launch_SelectProfile");
            var hasDownload = UrlSelectionItems.Any(item => item.IsSelected);
            var hasUpload = SelectedProfile.UploadUrls.Count > 0;
            return SelectedMode switch
            {
                TestMode.Download when !hasDownload => LocalizationService.Get("Launch_NoDownload"),
                TestMode.Upload when !hasUpload => LocalizationService.Get("Launch_NoUpload"),
                TestMode.Full when !hasDownload && !hasUpload => LocalizationService.Get("Launch_NoUrls"),
                _ => null // 双向模式只有一侧地址时仍可按另一侧测速。
            };
        }
    }

    [ObservableProperty]
    private ObservableCollection<NetworkAdapterInfo> _adapters = new();

    /// <summary>
    /// 网卡勾选列表（多网卡同时测速用）
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<AdapterSelectionItem> _adapterSelectionItems = new();

    /// <summary>
    /// 图表可切换的网卡选项（“合计” + 各网卡名）
    /// </summary>
    public ObservableCollection<string> ChartAdapterOptions { get; } = new();

    /// <summary>
    /// 当前图表显示的网卡曲线
    /// </summary>
    [ObservableProperty]
    private string _selectedChartAdapter = AllAdaptersLabel;
    private static string AllAdaptersLabel => LocalizationService.Get("Launch_AllAdapters");

    /// <summary>
    /// 全部网卡实时速率
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<AdapterRateItem> _allAdapterRates = new();


    [ObservableProperty]
    private ObservableCollection<SpeedTestProfile> _profiles = new();

    [ObservableProperty]
    private SpeedTestProfile? _selectedProfile;

    /// <summary>
    /// 选中配置下的可选下载 URL 列表（供 CheckBox 绑定）
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<UrlSelectionItem> _urlSelectionItems = new();

    /// <summary>
    /// 并发线程数（从设置读取）
    /// </summary>
    private int ThreadCount => _options.ThreadCount;

    /// <summary>
    /// 当前活跃线程数（实时显示）
    /// </summary>
    [ObservableProperty]
    private int _activeThreadCount;

    /// <summary>
    /// 是否正在测速
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(StartSelectedTestCommand))]
    private bool _isTesting;

    /// <summary>
    /// 状态文字
    /// </summary>
    [ObservableProperty]
    private string _statusText = LocalizationService.Get("Launch_Ready");
    private string _statusKey = "Launch_Ready";
    private object[] _statusArgs = [];

    private void SetStatus(string key, params object[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        RefreshStatusText();
    }

    private void RefreshStatusText()
    {
        var text = LocalizationService.Get(_statusKey);
        StatusText = _statusArgs.Length == 0 ? text : string.Format(text,
            _statusArgs.Select(arg => arg is TestMode mode ? LocalizationService.Get(mode.DisplayNameKey()) : arg).ToArray());
    }

    [ObservableProperty]
    private double? _downloadMbps;

    [ObservableProperty]
    private double? _uploadMbps;

    public string UploadMbpsDisplay => FormatHelper.FormatRate(UploadMbps);

    /// <summary>
    /// 总速率（下载+上传）
    /// </summary>
    public double? TotalRateMbps => DownloadMbps.HasValue || UploadMbps.HasValue ? (DownloadMbps ?? 0) + (UploadMbps ?? 0) : null;

    /// <summary>
    /// 是否存在最近一次测速结果
    /// </summary>
    public bool HasRecentResult => _lastResult != null;

    public double? RecentDownloadMbps => _lastResult?.DownloadMbps;

    public double? RecentUploadMbps => _lastResult?.UploadMbps;

    public double RecentLatencyMs => _lastResult?.LatencyMs ?? 0;

    /// <summary>
    /// 实时丢包率（百分比）
    /// </summary>
    [ObservableProperty]
    private double? _packetLossPercent;

    /// <summary>
    /// 丢包率收发计数文本
    /// </summary>
    [ObservableProperty]
    private string _packetLossDetail = "收 0/0";

    /// <summary>
    /// 丢包率显示文本
    /// </summary>
    public string PacketLossDisplay => PacketLossPercent.HasValue ? $"{PacketLossPercent.Value:F1}%" : "--";

    /// <summary>
    /// 丢包率颜色等级：0=无样本/0%，1=>0%，2=≥5%
    /// </summary>
    [ObservableProperty]
    private int _packetLossLevel;

    public long PacketLossSent => Interlocked.Read(ref _packetLossSent);

    public long PacketLossReceived => Interlocked.Read(ref _packetLossReceived);

    public string RecentPacketLossDisplay => _lastResult == null ? "--" : $"{_lastResult.PacketLoss:F1}%";

    /// <summary>
    /// 总流量（字节）
    /// </summary>
    [ObservableProperty]
    private long? _totalBytes;

    // BUG-D10：进度回调持续采集的分方向累计字节与峰值，供取消/停止测速结果补填（否则取消记录三列为 0）。
    private long _lastDownloadBytes;
    private long _lastUploadBytes;
    private double _peakDownloadMbps;
    private double _peakUploadMbps;

    [ObservableProperty]
    private double? _latencyMs;

    [ObservableProperty]
    private double? _jitterMs;

    /// <summary>
    /// 外网延迟（公网 IP Ping）
    /// </summary>
    [ObservableProperty]
    private double? _wanLatencyMs;

    /// <summary>
    /// 10 秒后平均网速
    /// </summary>
    [ObservableProperty]
    private double? _averageMbps;

    /// <summary>
    /// NIC 下载累计平均值
    /// </summary>
    [ObservableProperty]
    private double? _averageDownloadMbps;

    /// <summary>
    /// NIC 上传累计平均值
    /// </summary>
    [ObservableProperty]
    private double? _averageUploadMbps;

    [ObservableProperty]
    private double? _averageTotalMbps;

    /// <summary>
    /// 实时测速时长（秒）
    /// </summary>
    [ObservableProperty]
    private double? _elapsedSeconds;

    [ObservableProperty]
    private ObservableCollection<SpeedTestResult> _recentRecords = new();

    [ObservableProperty]
    private ObservableCollection<ObservablePoint> _downloadRatePoints = new();

    /// <summary>
    /// 上传速率数据点（图表绑定）
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<ObservablePoint> _uploadRatePoints = new();

    /// <summary>
    /// 每个 URL 的测速明细结果
    /// </summary>
    [ObservableProperty]
    private ObservableCollection<UrlTestDetail> _urlTestDetails = new();

    public ObservableCollection<ISeries> DownloadChartSeries { get; } = new();

    public ObservableCollection<ISeries> UploadChartSeries { get; } = new();

    public Axis[] XAxes { get; } = [new Axis { TextSize = 12 }];
    public Axis[] YAxes { get; } = [new Axis { TextSize = 12 }];

    // Skia 画笔不能直接使用 WPF 的 DynamicResource；切换主题时只重设画笔，不清空曲线点。
    internal void ApplyChartPalette(System.Windows.Media.Color download, System.Windows.Media.Color upload,
        System.Windows.Media.Color labels)
    {
        static SolidColorPaint Paint(System.Windows.Media.Color c) => new(new SkiaSharp.SKColor(c.R, c.G, c.B, c.A));
        void SetStroke(ISeries series, System.Windows.Media.Color color)
        {
            var paint = Paint(color);
            paint.StrokeThickness = 2;
            ((LineSeries<ObservablePoint>)series).Stroke = paint;
        }
        SetStroke(DownloadChartSeries[0], download);
        SetStroke(UploadChartSeries[0], upload);
        XAxes[0].LabelsPaint = Paint(labels);
        YAxes[0].LabelsPaint = Paint(labels);
    }

    // ==================== 回调方法 ====================

    partial void OnAdapterSelectionItemsChanged(ObservableCollection<AdapterSelectionItem> value)
    {
        _adapterSelectionInitialized = true;
        (_adapterObserver ??= new(NotifyAdapterSelection)).Bind(value);
    }

    private void NotifyAdapterSelection()
    {
        OnPropertyChanged(nameof(SelectedAdapterCount));
        OnPropertyChanged(nameof(AdapterError));
        StartSelectedTestCommand.NotifyCanExecuteChanged();
    }

    partial void OnUrlSelectionItemsChanged(ObservableCollection<UrlSelectionItem> value)
    {
        _profilesInitialized = true;
        (_urlObserver ??= new(NotifyProfileValidation)).Bind(value);
    }

    private void NotifyProfileValidation()
    {
        OnPropertyChanged(nameof(ProfileError));
        StartSelectedTestCommand.NotifyCanExecuteChanged();
    }

    // ObservableCollection 不转发项目的属性变化。保留已订阅项目的快照，以便 Clear/Reset 时也能解除旧订阅。
    private sealed class SelectionObserver<T>(Action changed) where T : INotifyPropertyChanged
    {
        private ObservableCollection<T>? _items;
        private T[] _subscribed = [];

        public void Bind(ObservableCollection<T> items)
        {
            if (_items != null) _items.CollectionChanged -= OnCollectionChanged;
            _items = items;
            _items.CollectionChanged += OnCollectionChanged;
            SubscribeItems();
        }

        private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SubscribeItems();

        private void SubscribeItems()
        {
            foreach (var item in _subscribed) item.PropertyChanged -= OnSelectionChanged;
            _subscribed = _items!.ToArray();
            foreach (var item in _subscribed) item.PropertyChanged += OnSelectionChanged;
            changed();
        }

        private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AdapterSelectionItem.IsSelected)) changed();
        }
    }

    private void OnLanguageChanged()
    {
        RefreshStatusText();
        NotifyAdapterSelection();
        NotifyProfileValidation();
        foreach (var item in AdapterSelectionItems) item.RefreshLanguage();
        foreach (var item in AllAdapterRates) item.RefreshLanguage();
        if (ChartAdapterOptions.Count == 0) return;
        var selected = SelectedChartAdapter;
        var wasTotal = selected == ChartAdapterOptions[0];
        ChartAdapterOptions[0] = AllAdaptersLabel;
        SelectedChartAdapter = wasTotal ? AllAdaptersLabel : selected;
    }

    partial void OnSelectedProfileChanged(SpeedTestProfile? value)
    {
        if (!_suppressDefaultUrlSelection) UpdateUrlSelectionItems();
    }

    partial void OnSelectedChartAdapterChanged(string value)
    {
        if (DownloadChartSeries.Count == 0 || UploadChartSeries.Count == 0) return;

        // 组合框重新绑定时会暂时清空 SelectedItem，不能把 null 传给字典。
        var total = string.IsNullOrEmpty(value) || value == AllAdaptersLabel;
        var dlPoints = !total && _downloadPointsByNic.TryGetValue(value, out var p) ? p : DownloadRatePoints;
        var ulPoints = !total && _uploadPointsByNic.TryGetValue(value, out var up) ? up : UploadRatePoints;

        DownloadChartSeries[0].Values = dlPoints;
        UploadChartSeries[0].Values = ulPoints;
    }


    // ==================== 构造函数 ====================

    public MainViewModel(ProfileService profileService, DataService dataService,
                         NetworkInfoService networkInfoService,
                         ISpeedTestServiceFactory speedTestFactory, IPageFactory pageFactory,
                         SpeedTestOptions options, NetworkMonitorService networkMonitorService)
    {
        _profileService = profileService;
        _dataService = dataService;
        _networkInfoService = networkInfoService;
        _speedTestFactory = speedTestFactory;
        _pageFactory = pageFactory;
        _options = options;
        _networkMonitorService = networkMonitorService;
        _multiNicMetricCallbacks = new MultiNicMetricCallbacks
        {
            OnLatency = OnNicLatency,
            OnWanLatency = OnNicWanLatency,
            OnJitterRtt = OnNicJitterRtt
        };
        _profileService.ProfilesChanged += OnProfilesChanged;
        _networkMonitorService.NetworkChanged += OnNetworkChanged;
        _options.AdapterFilterChanged += OnAdapterFilterChanged;
        LocalizationService.LanguageChanged += OnLanguageChanged;

        DownloadChartSeries.Add(new LineSeries<ObservablePoint>
        {
            Values = DownloadRatePoints,
            Fill = null,
            GeometrySize = 0,
            LineSmoothness = 0.3
        });

        UploadChartSeries.Add(new LineSeries<ObservablePoint>
        {
            Values = UploadRatePoints,
            Fill = null,
            GeometrySize = 0,
            LineSmoothness = 0.3
        });

        Application.Current.Dispatcher.InvokeAsync(LoadInitialDataAsync);
    }

    // ==================== 初始化 ====================

    private async Task LoadInitialDataAsync()
    {
        try
        {
            await RefreshAdaptersAsync();
            RefreshProfiles();
            await RefreshHistoryAsync();
            if (!IsBusy && _adapterSelectionInitialized) SetStatus("Launch_Ready");
        }
        catch (Exception ex)
        {
            SetStatus("Launch_InitFailed", ex.Message);
        }
    }

    /// <summary>
    /// 重新枚举网卡并刷新界面。测速过程中只记录待刷新标记，避免破坏测速监控。
    /// </summary>
    public async Task RefreshAdaptersAsync(bool userInitiated = false)
    {
        if (IsBusy)
        {
            _pendingAdapterRefresh = true;
            return;
        }

        if (!await _adapterRefreshGate.WaitAsync(0))
            return;

        try
        {
            var adapters = await Task.Run(() =>
            {
                _networkInfoService.InvalidateCache();
                return _networkInfoService.GetAdapters(_options.IncludeVirtualAdapters);
            });

            if (IsBusy)
            {
                _pendingAdapterRefresh = true;
                return;
            }

            if (Application.Current.Dispatcher.CheckAccess())
                ApplyAdapters(adapters, userInitiated);
            else
                await Application.Current.Dispatcher.InvokeAsync(() => ApplyAdapters(adapters, userInitiated));
        }
        catch (Exception ex)
        {
            Logger.Log($"[NIC] refresh failed: {ex.Message}");
            if (userInitiated || !_adapterSelectionInitialized) SetStatus("Launch_RefreshFailed", ex.Message);
        }
        finally
        {
            _adapterRefreshGate.Release();
        }
    }

    private void ApplyAdapters(List<NetworkAdapterInfo> adapters, bool userInitiated)
    {
        var previousSelected = AdapterSelectionItems
            .Where(x => x.IsSelected)
            .Select(x => x.Adapter.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var validIds = adapters.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedIds = previousSelected.Where(validIds.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var removedSelection = previousSelected.Count > 0 && selectedIds.Count == 0;
        var autoSwitched = false;

        // 首次加载、或原选中网卡都消失时，自动回退到有网关的网卡，避免测速无网卡可选。
        if (selectedIds.Count == 0 && adapters.Count > 0 && (!_adapterSelectionInitialized || removedSelection))
        {
            var fallback = adapters.FirstOrDefault(a => a.IsPhysical && !string.IsNullOrEmpty(a.Gateway))
                ?? adapters.FirstOrDefault(a => !string.IsNullOrEmpty(a.Gateway))
                ?? adapters.FirstOrDefault(a => a.IsPhysical)
                ?? adapters[0];
            autoSwitched = true;
            selectedIds.Add(fallback.Id);
        }

        Adapters = new ObservableCollection<NetworkAdapterInfo>(adapters);
        AdapterSelectionItems = new ObservableCollection<AdapterSelectionItem>(
            adapters.Select(a => new AdapterSelectionItem { Adapter = a, IsSelected = selectedIds.Contains(a.Id) }));
        if (!IsTesting)
        {
            var previousChart = SelectedChartAdapter;
            ChartAdapterOptions.Clear();
            ChartAdapterOptions.Add(AllAdaptersLabel);
            foreach (var a in adapters) ChartAdapterOptions.Add(a.Name ?? "");
            SelectedChartAdapter = ChartAdapterOptions.Contains(previousChart) ? previousChart : AllAdaptersLabel;

            var currentNames = adapters.Select(a => a.Name ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var key in _downloadPointsByNic.Keys.Where(k => !currentNames.Contains(k)).ToList())
                _downloadPointsByNic.Remove(key);
            foreach (var key in _uploadPointsByNic.Keys.Where(k => !currentNames.Contains(k)).ToList())
                _uploadPointsByNic.Remove(key);
            foreach (var a in adapters)
            {
                var name = a.Name ?? "";
                if (!_downloadPointsByNic.ContainsKey(name))
                    _downloadPointsByNic[name] = new ObservableCollection<ObservablePoint>();
                if (!_uploadPointsByNic.ContainsKey(name))
                    _uploadPointsByNic[name] = new ObservableCollection<ObservablePoint>();
            }
        }

        if (adapters.Count == 0)
            SetStatus("Launch_NoAdapters");
        else if (userInitiated)
            SetStatus("Launch_Refreshed", adapters.Count);
        else if (autoSwitched)
            SetStatus("Launch_Switched");
    }

    [RelayCommand]
    private async Task RefreshAdapters() => await RefreshAdaptersAsync(userInitiated: true);

    private void OnProfilesChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(RefreshProfiles);
    }

    private void OnAdapterFilterChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(() => _ = RefreshAdaptersAsync());
    }
    private void OnNetworkChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(() => _ = RefreshAdaptersAsync());
    }


    // ==================== 命令 ====================

    internal IAsyncRelayCommand GetStartCommand(TestMode mode) => mode switch
    {
        TestMode.Upload => StartUploadTestCommand,
        TestMode.Full => StartFullTestCommand,
        _ => StartDownloadTestCommand
    };

    private bool CanStartSelectedTest() => CurrentPage == null && !IsBusy && _profilesInitialized &&
        _adapterSelectionInitialized && ProfileError == null && AdapterError == null;

    [RelayCommand(CanExecute = nameof(CanStartSelectedTest))]
    private Task StartSelectedTestAsync()
    {
        var command = GetStartCommand(SelectedMode);
        return CanStartSelectedTest() && command.CanExecute(null) ? command.ExecuteAsync(null) : Task.CompletedTask;
    }

    [RelayCommand]
    private async Task StartDownloadTestAsync()
    {
        if (IsBusy) return;
        if (_apiStart == null && System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;

        var selectedUrls = UrlSelectionItems.Where(i => i.IsSelected).Select(i => i.Url).ToList();
        if (selectedUrls.Count == 0)
        {
            SetStatus("Launch_NoDownload");
            return;
        }

        var selectedAdapters = GetSelectedAdapters();
        if (selectedAdapters.Count == 0)
        {
            SetStatus("Launch_SelectAdapter");
            return;
        }

        if (!await PrepareAndStartAsync(selectedUrls, TestMode.Download)) return;
        try
        {
            var svc = _speedTestFactory.Create();
            var gw = _networkInfoService.FindPingableGateway(selectedAdapters);
            Logger.Log($"测速启动: gateway={gw ?? "null"}, adapters={selectedAdapters.Count}");
            var pn = SelectedProfile?.Name ?? "未知配置";

            if (selectedAdapters.Count == 1)
            {
                var result = await svc.RunMultiUrlTestAsync(
                    selectedUrls, ThreadCount, selectedAdapters, pn, gateway: gw,
                    onUrlProgress: null,
                    onDownloadProgress: SingleDownloadProgress(selectedAdapters[0]),
                    onUploadProgress: SingleUploadProgress(selectedAdapters[0]),
                    onAdapterRates: SingleAdapterRates(selectedAdapters[0]),
                    onActiveThreadCount: OnActiveThreadCount,
                    onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                    onPacketLoss: OnPacketLossSample,
                    onAverageSpeed: OnAverageSpeed, onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                    onTotalBytes: OnTotalBytes,
                    ct: _cts!.Token);
                FinishTest(result);
            }
            else
            {
                var results = await svc.RunMultiNicTestsAsync(
                    selectedUrls, new List<string>(), ThreadCount, selectedAdapters, pn, gateway: gw,
                    onNicDownloadProgress: OnNicDownloadProgress,
                    onNicUploadProgress: OnNicUploadProgress,
                    onNicAdapterRates: OnNicAdapterRates,
                    onDownloadProgress: OnDownloadProgress,
                    onUploadProgress: OnUploadProgress,
                    onAdapterRates: OnAdapterRates,
                    onActiveThreadCount: OnActiveThreadCount,
                    onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                    onPacketLoss: OnPacketLossSample,
                    onAverageSpeed: OnAverageSpeed, onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                    onTotalBytes: OnTotalBytes,
                    metricCallbacks: _multiNicMetricCallbacks,
                    ct: _cts!.Token);
                FinishMultiNicTest(results);
            }
        }
        catch (OperationCanceledException) { FinishTestCancelled(); }
        catch (Exception ex) { Logger.Log($"测速失败: {ex}"); SetStatus("Launch_Failed", ex.Message); }
        finally { CleanupTest(); }
    }

    [RelayCommand]
    private async Task StartUploadTestAsync()
    {
        if (IsBusy) return;
        if (_apiStart == null && System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;

        var selectedUrls = SelectedProfile?.UploadUrls ?? new();
        if (selectedUrls.Count == 0) { SetStatus("Launch_NoUpload"); return; }
        var selectedAdapters = GetSelectedAdapters();
        if (selectedAdapters.Count == 0) { SetStatus("Launch_SelectAdapter"); return; }

        if (!await PrepareAndStartAsync(selectedUrls, TestMode.Upload)) return;
        try
        {
            var svc = _speedTestFactory.Create();
            var gw = _networkInfoService.FindPingableGateway(selectedAdapters);
            if (selectedAdapters.Count == 1)
            {
                var result = await svc.RunUploadTestAsync(
                    selectedUrls, ThreadCount, selectedAdapters, SelectedProfile?.Name ?? "未知配置",
                    gateway: gw,
                    onDownloadProgress: SingleDownloadProgress(selectedAdapters[0]),
                    onUploadProgress: SingleUploadProgress(selectedAdapters[0]),
                    onAdapterRates: SingleAdapterRates(selectedAdapters[0]),
                    onActiveThreadCount: OnActiveThreadCount,
                    onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                    onPacketLoss: OnPacketLossSample,
                    onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                    onTotalBytes: OnTotalBytes,
                    ct: _cts!.Token);
                FinishTest(result);
            }
            else
            {
                var results = await svc.RunMultiNicTestsAsync(
                    new List<string>(), selectedUrls, ThreadCount, selectedAdapters, SelectedProfile?.Name ?? "未知配置",
                    gateway: gw,
                    onNicDownloadProgress: OnNicDownloadProgress,
                    onNicUploadProgress: OnNicUploadProgress,
                    onNicAdapterRates: OnNicAdapterRates,
                    onDownloadProgress: OnDownloadProgress,
                    onUploadProgress: OnUploadProgress,
                    onAdapterRates: OnAdapterRates,
                    onActiveThreadCount: OnActiveThreadCount,
                    onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                    onPacketLoss: OnPacketLossSample,
                    onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                    onTotalBytes: OnTotalBytes,
                    metricCallbacks: _multiNicMetricCallbacks,
                    ct: _cts!.Token);
                FinishMultiNicTest(results);
            }
        }
        catch (OperationCanceledException) { FinishTestCancelled(); }
        catch (Exception ex) { Logger.Log($"测速失败: {ex}"); SetStatus("Launch_Failed", ex.Message); }
        finally { CleanupTest(); }
    }

    [RelayCommand]
    private async Task StartFullTestAsync()
    {
        if (IsBusy) return;
        if (_apiStart == null && System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase) return;
        var dlUrls = UrlSelectionItems.Where(i => i.IsSelected).Select(i => i.Url).ToList();
        var ulUrls = SelectedProfile?.UploadUrls ?? new();
        if (dlUrls.Count == 0 && ulUrls.Count == 0) { SetStatus("Launch_NoUrls"); return; }
        var selectedAdapters = GetSelectedAdapters();
        if (selectedAdapters.Count == 0) { SetStatus("Launch_SelectAdapter"); return; }

        var effectiveMode = dlUrls.Count > 0 && ulUrls.Count > 0
            ? TestMode.Full
            : dlUrls.Count > 0 ? TestMode.Download : TestMode.Upload;
        if (!await PrepareAndStartAsync(dlUrls.Concat(ulUrls).Distinct().ToList(), effectiveMode,
                dlUrls.Count + ulUrls.Count)) return;
        try
        {
            var svc = _speedTestFactory.Create();
            var gw = _networkInfoService.FindPingableGateway(selectedAdapters);
            if (effectiveMode == TestMode.Upload)
            {
                if (selectedAdapters.Count == 1)
                {
                    var result = await svc.RunUploadTestAsync(ulUrls, ThreadCount, selectedAdapters, SelectedProfile?.Name ?? "未知配置",
                        gateway: gw,
                        onDownloadProgress: SingleDownloadProgress(selectedAdapters[0]), onUploadProgress: SingleUploadProgress(selectedAdapters[0]),
                        onAdapterRates: SingleAdapterRates(selectedAdapters[0]), onActiveThreadCount: OnActiveThreadCount,
                        onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                        onPacketLoss: OnPacketLossSample,
                        onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                        onTotalBytes: OnTotalBytes,
                        ct: _cts!.Token);
                    FinishTest(result);
                }
                else
                {
                    var results = await svc.RunMultiNicTestsAsync(new List<string>(), ulUrls, ThreadCount, selectedAdapters, SelectedProfile?.Name ?? "未知配置",
                        gateway: gw,
                        onNicDownloadProgress: OnNicDownloadProgress, onNicUploadProgress: OnNicUploadProgress, onNicAdapterRates: OnNicAdapterRates,
                        onDownloadProgress: OnDownloadProgress, onUploadProgress: OnUploadProgress,
                        onAdapterRates: OnAdapterRates, onActiveThreadCount: OnActiveThreadCount,
                        onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                        onPacketLoss: OnPacketLossSample,
                        onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                        onTotalBytes: OnTotalBytes,
                        metricCallbacks: _multiNicMetricCallbacks,
                        ct: _cts!.Token);
                    FinishMultiNicTest(results);
                }
            }
            else if (effectiveMode == TestMode.Download)
            {
                if (selectedAdapters.Count == 1)
                {
                    var result = await svc.RunMultiUrlTestAsync(dlUrls, ThreadCount, selectedAdapters, SelectedProfile?.Name ?? "未知配置",
                        gateway: gw,
                        onDownloadProgress: SingleDownloadProgress(selectedAdapters[0]), onUploadProgress: SingleUploadProgress(selectedAdapters[0]),
                        onAdapterRates: SingleAdapterRates(selectedAdapters[0]), onActiveThreadCount: OnActiveThreadCount,
                        onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                        onPacketLoss: OnPacketLossSample,
                        onAverageSpeed: OnAverageSpeed,
                        onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                        onTotalBytes: OnTotalBytes,
                        ct: _cts!.Token);
                    FinishTest(result);
                }
                else
                {
                    var results = await svc.RunMultiNicTestsAsync(dlUrls, new List<string>(), ThreadCount, selectedAdapters, SelectedProfile?.Name ?? "未知配置",
                        gateway: gw,
                        onNicDownloadProgress: OnNicDownloadProgress, onNicUploadProgress: OnNicUploadProgress, onNicAdapterRates: OnNicAdapterRates,
                        onDownloadProgress: OnDownloadProgress, onUploadProgress: OnUploadProgress,
                        onAdapterRates: OnAdapterRates, onActiveThreadCount: OnActiveThreadCount,
                        onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                        onPacketLoss: OnPacketLossSample,
                        onAverageSpeed: OnAverageSpeed, onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                        onTotalBytes: OnTotalBytes,
                    metricCallbacks: _multiNicMetricCallbacks,
                        ct: _cts!.Token);
                    FinishMultiNicTest(results);
                }
            }
            else if (selectedAdapters.Count == 1)
            {
                var result = await svc.RunFullTestAsync(dlUrls, ulUrls, ThreadCount, selectedAdapters, SelectedProfile?.Name ?? "未知配置",
                    gateway: gw,
                    onDownloadProgress: SingleDownloadProgress(selectedAdapters[0]), onUploadProgress: SingleUploadProgress(selectedAdapters[0]),
                    onAdapterRates: SingleAdapterRates(selectedAdapters[0]), onActiveThreadCount: OnActiveThreadCount,
                    onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                    onPacketLoss: OnPacketLossSample,
                    onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                    onTotalBytes: OnTotalBytes,
                    ct: _cts!.Token);
                FinishTest(result);
            }
            else
            {
                var results = await svc.RunMultiNicTestsAsync(dlUrls, ulUrls, ThreadCount, selectedAdapters, SelectedProfile?.Name ?? "未知配置",
                    gateway: gw,
                    onNicDownloadProgress: OnNicDownloadProgress, onNicUploadProgress: OnNicUploadProgress, onNicAdapterRates: OnNicAdapterRates,
                    onDownloadProgress: OnDownloadProgress, onUploadProgress: OnUploadProgress,
                    onAdapterRates: OnAdapterRates, onActiveThreadCount: OnActiveThreadCount,
                    onLatency: OnLatency, onWanLatency: OnWanLatency, onJitter: OnJitterSample,
                    onPacketLoss: OnPacketLossSample,
                    onAverageDownload: OnAverageDownload, onAverageUpload: OnAverageUpload, onAverageTotal: OnAverageTotal,
                    onTotalBytes: OnTotalBytes,
                    metricCallbacks: _multiNicMetricCallbacks,
                    ct: _cts!.Token);
                FinishMultiNicTest(results);
            }
        }
        catch (OperationCanceledException) { FinishTestCancelled(); }
        catch (Exception ex) { Logger.Log($"测速失败: {ex}"); SetStatus("Launch_Failed", ex.Message); }
        finally { CleanupTest(); }
    }


    // ==================== 共用辅助 ====================

    private Task<bool> PrepareAndStartAsync(List<string> urls, TestMode mode, int? urlCount = null) =>
        PrepareAndStartAsync(urlCount ?? urls.Count, mode, token => ShowPreparingDialogAsync(urls, token));

    /// <summary>
    /// 准备与启动在同一个忙碌区间内：准备被取消时绝不短暂进入运行态，
    /// 也不产生一条没有实际测速的取消记录。
    /// </summary>
    internal async Task<bool> PrepareAndStartAsync(int urlCount, TestMode mode, Func<CancellationToken, Task> prepare,
        Action<int, TestMode>? start = null)
    {
        if (IsBusy) return false;
        var api = _apiStart;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(api?.Token ?? default);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        _preparation = request;
        try
        {
            // 与准备共用 15 秒预算。即使探测尚未退出，也应及时向该请求报告停止/超时。
            using (var registration = api == null ? default : timeout.Token.Register(api.Reject))
            {
                NotifyPreparationChanged();
                SetStatus("Launch_Preparing");
                await prepare(timeout.Token);
            }
            // 服务的最后一帧进度可能晚于取消请求，必须以令牌而非进度百分比为准。
            timeout.Token.ThrowIfCancellationRequested();
            (start ?? StartTestCommon)(urlCount, mode);
            api?.Confirmation.TrySetResult(WebTestStartOutcome.RunningConfirmed);
            return true;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            SetStatus(request.IsCancellationRequested ? "Launch_Cancelled" : "Launch_TimedOut");
            return false;
        }
        catch (Exception ex)
        {
            Logger.Log($"Test preparation failed: {ex}");
            SetStatus("Launch_StartFailed", ex.Message);
            if (IsTesting) CleanupTest();
            return false;
        }
        finally
        {
            if (!IsTesting)
            {
                api?.Reject();
                ClearApiInitiatedTest();
            }
            _preparation = null;
            NotifyPreparationChanged();
            ApplyPendingAdapterRefresh();
        }
    }

    private void NotifyPreparationChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        StartSelectedTestCommand.NotifyCanExecuteChanged();
    }

    private async Task ShowPreparingDialogAsync(List<string> urls, CancellationToken token)
    {
        var dlg = new Views.PreparingWindow { Owner = Application.Current.MainWindow };
        void CancelOnClose(object? sender, EventArgs args) => _preparation?.Cancel();
        dlg.Closed += CancelOnClose;
        try
        {
            dlg.Show();
            IProgress<int> progress = new Progress<int>(dlg.UpdateProgress);
            await Task.Run(() => _speedTestFactory.Create().PrepareUrlsAsync(urls, token,
                (percent, _) => progress.Report(percent)), token);
        }
        finally
        {
            dlg.Closed -= CancelOnClose;
            if (dlg.IsVisible) dlg.Close();
        }
    }

    private void StartTestCommon(int urlCount, TestMode mode)
    {
        _cts = new CancellationTokenSource();
        IsTesting = true;
        _startUrlCount = urlCount;
        _currentTestMode = mode;
        ShowDownloadMetrics = mode is TestMode.Download or TestMode.Full;
        ShowUploadMetrics = mode is TestMode.Upload or TestMode.Full;
        ShowTotalMetrics = mode == TestMode.Full;
        (Application.Current.MainWindow as Views.MainWindow)?.SetChartFocus(mode);
        SetStatus("Launch_Running", urlCount, mode);
        ActiveThreadCount = 0;
        ElapsedSeconds = null;
        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(0.2) };
        var sw = Stopwatch.StartNew();
        _stopwatch = sw;
        _elapsedTickHandler = (_, _) =>
        {
            if (!IsTesting) return;
            var t = Math.Min(sw.Elapsed.TotalSeconds, _options.TestTimeoutSec);
            ElapsedSeconds = t;
            if (DownloadMbps.HasValue)
            {
                DownloadRatePoints.Add(new ObservablePoint(t, DownloadMbps.Value));
                var exDl = DownloadRatePoints.Count - 500;
                if (exDl > 0) DownloadRatePoints.RemoveAt(0);
            }
            if (UploadMbps.HasValue)
            {
                UploadRatePoints.Add(new ObservablePoint(t, UploadMbps.Value));
                var exUl = UploadRatePoints.Count - 500;
                if (exUl > 0) UploadRatePoints.RemoveAt(0);
            }
        };
        _elapsedTimer.Tick += _elapsedTickHandler;
        _elapsedTimer.Start();

        DownloadMbps = null;
        UploadMbps = null;
        OnPropertyChanged(nameof(UploadMbpsDisplay));
        OnPropertyChanged(nameof(TotalRateMbps));
        LatencyMs = null; WanLatencyMs = null; JitterMs = null;
        lock (_latencyLock) { _lanLatencies.Clear(); _wanLatencies.Clear(); _jitterSamples.Clear(); }
        Logger.Log($"[D-START] lists cleared: lan=0 wan=0 jitter=0 delaySec={_options.AverageDelaySec}");
        AverageMbps = null; AverageDownloadMbps = null; AverageUploadMbps = null; AverageTotalMbps = null;
        _maxActiveThreadCount = 0;
        _packetLossSent = 0; _packetLossReceived = 0;
        PacketLossPercent = null;
        PacketLossDetail = string.Format(LocalizationService.Get("Metric_PacketLossDetail"), 0L, 0L);
        PacketLossLevel = 0;
        OnPropertyChanged(nameof(PacketLossDisplay));
        TotalBytes = null;
        _lastDownloadBytes = 0; _lastUploadBytes = 0;
        _peakDownloadMbps = 0; _peakUploadMbps = 0;
        DownloadRatePoints.Clear();
        UploadRatePoints.Clear();
        UrlTestDetails.Clear();
        _downloadPointsByNic.Clear();
        _uploadPointsByNic.Clear();
        ChartAdapterOptions.Clear();
        ChartAdapterOptions.Add(AllAdaptersLabel);

        _nicQuality.Clear();
        AllAdapterRates.Clear();
        foreach (var item in AdapterSelectionItems.Where(x => x.IsSelected))
        {
            var a = item.Adapter;
            ChartAdapterOptions.Add(a.Name);
            _downloadPointsByNic[a.Name] = new ObservableCollection<ObservablePoint>();
            _uploadPointsByNic[a.Name] = new ObservableCollection<ObservablePoint>();
            AllAdapterRates.Add(new AdapterRateItem { AdapterId = a.Id, Name = a.Name, IpAddress = a.IPAddress, IsVirtual = a.IsVirtual, StatusText = LocalizationService.Get("Launch_Testing") });
        }
        SelectedChartAdapter = AllAdaptersLabel;
    }

    private void FinishTestCancelled()
    {
        var result = new SpeedTestResult
        {
            TestType = (_currentTestMode ?? TestMode.Download).ToTestType(),
            DownloadMbps = DownloadMbps,
            UploadMbps = UploadMbps,
            TotalBytes = TotalBytes ?? 0,
            LatencyMs = LatencyMs ?? 0,
            WanLatencyMs = WanLatencyMs,
            PacketLoss = PacketLossPercent ?? 0,
            NodeName = SelectedProfile?.Name ?? "",
            NetworkAdapterName = string.Join(", ", GetSelectedAdapters().Select(a => a.Name ?? "")),
            ThreadCount = _options.AdaptiveThreadsEnabled && _maxActiveThreadCount > 0 ? _maxActiveThreadCount : ThreadCount,
            DurationSeconds = _stopwatch?.Elapsed.TotalSeconds ?? 0,
            UrlDetails = new()
        };
        // BUG-D10：取消结果手工构造时只带 TotalBytes，需补填分方向字节与峰值，否则落库历史三列为 0。
        ApplyCancelledTrafficCounters(result, _lastDownloadBytes, _lastUploadBytes, _peakDownloadMbps, _peakUploadMbps);
        FinishTest(result, showDialog: true);
        SetStatus("Launch_Cancelled");
    }

    /// <summary>
    /// 取消/停止测速结果补填分方向字节与峰值（BUG-D10）。按测速模式把进度回调采集到的分方向累计字节与峰值
    /// 写入结果：下载只填下载侧、上传只填上传侧、双向两侧都填且峰值按分方向之和（与多网卡聚合 PeakMbps=Sum 口径一致）。
    /// </summary>
    internal static void ApplyCancelledTrafficCounters(SpeedTestResult result, long downloadBytes, long uploadBytes,
        double peakDownloadMbps, double peakUploadMbps)
    {
        switch (TestModeExtensions.FromTestType(result.TestType))
        {
            case TestMode.Upload:
                result.BytesDownloaded = 0;
                result.BytesUploaded = uploadBytes;
                result.PeakMbps = peakUploadMbps;
                break;
            case TestMode.Full:
                result.BytesDownloaded = downloadBytes;
                result.BytesUploaded = uploadBytes;
                result.PeakMbps = peakDownloadMbps + peakUploadMbps;
                break;
            default: // 下载
                result.BytesDownloaded = downloadBytes;
                result.BytesUploaded = 0;
                result.PeakMbps = peakDownloadMbps;
                break;
        }
    }

    private void FinishTest(SpeedTestResult result, bool showDialog = true)
    {
        // API 发起的测速不弹模态结果窗：模态窗口会阻塞 UI 线程直到用户关闭，
        // 期间 IsTesting 保持 true、Dispatcher 无法响应，Web API 全部超时。
        if (ConsumeApiInitiatedTest()) showDialog = false;
        int lanCount, wanCount, jitterCount;
        lock (_latencyLock) { lanCount = _lanLatencies.Count; wanCount = _wanLatencies.Count; jitterCount = _jitterSamples.Count; }
        Logger.Log($"[D-FIN1] VM.LatencyMs={LatencyMs:F1} VM.WanLatencyMs={WanLatencyMs:F1} VM.JitterMs={JitterMs:F1} lists: lan={lanCount} wan={wanCount} jitter={jitterCount}");
        lock (_latencyLock) { if (_lanLatencies.Count > 0) { result.LatencyMs = _lanLatencies.Average(); } }
        lock (_latencyLock) { if (_wanLatencies.Count > 0) result.WanLatencyMs = _wanLatencies.Average(); }
        result.WanLatencyMs = (result.WanLatencyMs ?? 0) > 0 ? result.WanLatencyMs : null;
        var j = ComputeJitter();
        result.PacketLoss = PacketLossPercent ?? 0;
        result.JitterMs = double.IsNaN(j) ? null : j;
        Logger.Log($"[D-FIN2] result.LatencyMs={result.LatencyMs:F1}(AVG) VM.LatencyMs={LatencyMs:F1}(LAST) result.WanLatencyMs={result.WanLatencyMs:F1}(AVG) VM.WanLatencyMs={WanLatencyMs:F1}(LAST) result.JitterMs={result.JitterMs:F1} VM.JitterMs={JitterMs:F1}");
        result.AverageTotalMbps = _currentTestMode switch { TestMode.Download => AverageDownloadMbps ?? 0, TestMode.Upload => AverageUploadMbps ?? 0, _ => AverageTotalMbps ?? 0 };
        result.TotalBytes = TotalBytes ?? 0;
        result.TestType = (_currentTestMode ?? TestMode.Download).ToTestType();
        if (_currentTestMode == TestMode.Upload) result.DownloadMbps = null;
        if (_currentTestMode == TestMode.Download) result.UploadMbps = null;
        UrlTestDetails = new ObservableCollection<UrlTestDetail>(result.UrlDetails);

        // 落库与“最近结果/历史列表”属于数据正确性，与是否弹模态窗无关：GUI 与 Web API 两条路径都必须执行。
        // 只有下方的结果窗（ShowDialog）才允许受 showDialog/API 标记门控。修复 BUG-API-SAVE-008。
        PersistResultAndUpdateRecent(result);

        var ok = result.UrlDetails.Count(d => !d.IsFailed);
        var fail = result.UrlDetails.Count(d => d.IsFailed);
        // 单向测速保留总地址数；所有模式都明确显示失败或超时的数量。
        var succeeded = _currentTestMode is TestMode.Download or TestMode.Upload ? $"{ok}/{_startUrlCount}" : ok.ToString();
        SetStatus(fail > 0 ? "Launch_Partial" : "Launch_Done", succeeded, fail);

        if (showDialog)
        {
            var dlg = new Views.TestResultWindow(
                _currentTestMode ?? TestMode.Download, ElapsedSeconds ?? 0,
                result.DownloadMbps ?? 0, result.UploadMbps,
                TotalBytes ?? 0,
                AverageTotalMbps ?? double.NaN, result.LatencyMs, result.WanLatencyMs ?? double.NaN,
                result.JitterMs ?? double.NaN,
                result.PacketLoss,
                ExportResult)
            {
                Owner = Application.Current.MainWindow
            };
            dlg.ShowDialog();

            TestCompletedNotify?.Invoke(
                "NetSpeedTest",
                string.Format(LocalizationService.Get("Notify_ResultSummary"),
                    FormatHelper.FormatRate(result.DownloadMbps),
                    FormatHelper.FormatRate(result.UploadMbps),
                    FormatHelper.FormatRate(AverageTotalMbps ?? 0)));
        }
    }

    /// <summary>
    /// 落库本次结果并刷新“最近结果/历史列表”。不触碰任何 WPF 模态窗口，故 GUI 与 Web API
    /// （showDialog=false）路径都必须无条件调用（修复 BUG-API-SAVE-008：此前整段被误置于弹窗门控内，
    /// API 发起的测速既不落库也不更新最近结果）。落库走后台线程、失败只记日志，不反杀 UI 状态；
    /// _lastResult/RecentRecords 在调用线程同步赋值，使 /api/status.recentResult 结束即可读、不等 DB flush。
    /// </summary>
    internal void PersistResultAndUpdateRecent(SpeedTestResult result)
    {
        var persist = PersistHook ?? _dataService.SaveResult;
        _ = Task.Run(() => { try { persist(result); } catch (Exception ex) { Logger.Log($"SaveResult failed: {ex.Message}"); } });
        _lastMultiNicResults = null;
        _lastResult = result;
        OnPropertyChanged(nameof(HasRecentResult));
        OnPropertyChanged(nameof(RecentDownloadMbps));
        OnPropertyChanged(nameof(RecentUploadMbps));
        OnPropertyChanged(nameof(RecentLatencyMs));
        OnPropertyChanged(nameof(RecentPacketLossDisplay));
        RecentRecords.Insert(0, result);
        while (RecentRecords.Count > 20)
            RecentRecords.RemoveAt(RecentRecords.Count - 1);
    }

    private void FinishMultiNicTest(List<SpeedTestResult> results)
    {
        if (results == null || results.Count == 0) { SetStatus("Launch_NoResults"); return; }
        var apiInitiated = ConsumeApiInitiatedTest();

        var batchId = Guid.NewGuid().ToString("N");
        var aggregate = new SpeedTestResult
        {
            Timestamp = DateTime.Now,
            DownloadMbps = results.Sum(r => r.DownloadMbps ?? 0),
            UploadMbps = results.Sum(r => r.UploadMbps ?? 0),
            PeakMbps = results.Sum(r => r.PeakMbps),
            LatencyMs = results.Max(r => r.LatencyMs),
            JitterMs = results.Max(r => r.JitterMs),
            WanLatencyMs = results.Max(r => r.WanLatencyMs),
            NodeName = SelectedProfile?.Name ?? "",
            NetworkAdapterName = string.Join(", ", results.Select(r => r.NetworkAdapterName)),
            BytesDownloaded = results.Sum(r => r.BytesDownloaded),
            BytesUploaded = results.Sum(r => r.BytesUploaded),
            DurationSeconds = results.Max(r => r.DurationSeconds),
            ThreadCount = _options.AdaptiveThreadsEnabled ? Math.Max(1, results.Sum(r => r.ThreadCount)) : ThreadCount,
            TestType = (_currentTestMode ?? TestMode.Download).ToTestType(),
            TotalBytes = TotalBytes ?? 0,
            AverageTotalMbps = _currentTestMode switch { TestMode.Download => AverageDownloadMbps ?? 0, TestMode.Upload => AverageUploadMbps ?? 0, _ => AverageTotalMbps ?? 0 },
            BatchId = batchId
        };
        ApplyPerNicQuality(results, aggregate);



        aggregate.PacketLoss = PacketLossPercent ?? 0;
        if (_currentTestMode == TestMode.Upload) aggregate.DownloadMbps = null;
        if (_currentTestMode == TestMode.Download) aggregate.UploadMbps = null;

        foreach (var r in results)
        {
            r.Timestamp = aggregate.Timestamp;
            r.BatchId = batchId;
            r.TestType = (_currentTestMode ?? TestMode.Download).ToTestType();
            r.AverageTotalMbps = aggregate.AverageTotalMbps;
            r.TotalBytes = r.BytesDownloaded + r.BytesUploaded;



            r.PacketLoss = aggregate.PacketLoss;
            if (_currentTestMode == TestMode.Upload) r.DownloadMbps = null;
            if (_currentTestMode == TestMode.Download) r.UploadMbps = null;
            _ = Task.Run(() => { try { _dataService.SaveResult(r); } catch (Exception ex) { Logger.Log($"SaveResult failed: {ex.Message}"); } });
            RecentRecords.Insert(0, r);
        }
        while (RecentRecords.Count > 20) RecentRecords.RemoveAt(RecentRecords.Count - 1);

        _lastMultiNicResults = results.ToList();
        _lastResult = aggregate;
        OnPropertyChanged(nameof(HasRecentResult));
        OnPropertyChanged(nameof(RecentDownloadMbps));
        OnPropertyChanged(nameof(RecentUploadMbps));
        OnPropertyChanged(nameof(RecentLatencyMs));
        OnPropertyChanged(nameof(RecentPacketLossDisplay));
        var successCount = results.Count(r => string.IsNullOrEmpty(r.ErrorMessage));
        var failCount = results.Count - successCount;
        SetStatus(failCount > 0 ? "Launch_AdaptersPartial" : "Launch_AdaptersDone", successCount, failCount);

        var dlg = new Views.TestResultWindow(
            _currentTestMode ?? TestMode.Download, ElapsedSeconds ?? 0,
            aggregate.DownloadMbps ?? 0, aggregate.UploadMbps,
            TotalBytes ?? 0,
            aggregate.AverageTotalMbps, aggregate.LatencyMs, aggregate.WanLatencyMs ?? double.NaN,
            aggregate.JitterMs ?? double.NaN,
            aggregate.PacketLoss,
            ExportResult,
            results)
        { Owner = Application.Current.MainWindow };

        // API 发起的测速不弹模态结果窗（同上）。
        if (!apiInitiated) dlg.ShowDialog();

        TestCompletedNotify?.Invoke("NetSpeedTest",
            string.Format(LocalizationService.Get("Notify_ResultSummary"),
                FormatHelper.FormatRate(aggregate.DownloadMbps),
                FormatHelper.FormatRate(aggregate.UploadMbps),
                FormatHelper.FormatRate(aggregate.AverageTotalMbps)));
    }
    private void CleanupTest()
    {
        (Application.Current.MainWindow as Views.MainWindow)?.SetChartFocus(null);
        if (_elapsedTimer != null && _elapsedTickHandler != null)
            _elapsedTimer.Tick -= _elapsedTickHandler;
        _elapsedTimer?.Stop();
        _elapsedTimer = null;
        _elapsedTickHandler = null;
        _stopwatch?.Stop();
        _stopwatch = null;
        ClearApiInitiatedTest();

        Logger.Log($"[D-END] VM final: LatencyMs={LatencyMs:F1} WanLatencyMs={WanLatencyMs:F1} JitterMs={JitterMs:F1}");
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        ShowDownloadMetrics = true;
        ShowUploadMetrics = true;
        ShowTotalMetrics = true;
        IsTesting = false;
        ApplyPendingAdapterRefresh();
    }

    private void ApplyPendingAdapterRefresh()
    {
        if (!_pendingAdapterRefresh || IsBusy) return;
        _pendingAdapterRefresh = false;
        _ = RefreshAdaptersAsync();
    }

    // ==================== 回调（避免 lambda 重复分配） ====================



    /// <summary>
    /// 单卡测速时，同时更新汇总指标和该网卡曲线/速率条。
    /// </summary>
    private Action<double, double, long> SingleDownloadProgress(NetworkAdapterInfo adapter) =>
        (elapsed, rate, bytes) =>
        {
            OnDownloadProgress(elapsed, rate, bytes);
            OnNicDownloadProgress(adapter, elapsed, rate, bytes);
        };

    private Action<double, double, long> SingleUploadProgress(NetworkAdapterInfo adapter) =>
        (elapsed, rate, bytes) =>
        {
            OnUploadProgress(elapsed, rate, bytes);
            OnNicUploadProgress(adapter, elapsed, rate, bytes);
        };

    private Action<string, double, double> SingleAdapterRates(NetworkAdapterInfo adapter) =>
        (_, downloadMbps, uploadMbps) => OnNicAdapterRates(adapter, downloadMbps, uploadMbps);
    private void OnDownloadProgress(double elapsed, double totalRate, long totalBytes)
    {
        if (!IsTesting) return;
        if (_currentTestMode == TestMode.Upload) return;
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            DownloadMbps = totalRate;
            _lastDownloadBytes = totalBytes;
            if (totalRate > _peakDownloadMbps) _peakDownloadMbps = totalRate;
            OnPropertyChanged(nameof(TotalRateMbps));
        });
    }

    private void OnUploadProgress(double elapsed, double totalRate, long totalBytes)
    {
        if (!IsTesting) return;
        if (_currentTestMode == TestMode.Download) return;
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            UploadMbps = totalRate;
            _lastUploadBytes = totalBytes;
            if (totalRate > _peakUploadMbps) _peakUploadMbps = totalRate;
            OnPropertyChanged(nameof(UploadMbpsDisplay));
            OnPropertyChanged(nameof(TotalRateMbps));
        });
    }

    private void OnAdapterRates(string name, double dl, double ul)
    {
        if (!IsTesting) return;
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var item = AllAdapterRates.FirstOrDefault(r => r.Name == name);
            if (item != null) { item.DownloadMbps = dl; item.UploadMbps = ul; }
        });
    }

    private void OnNicDownloadProgress(NetworkAdapterInfo adapter, double elapsed, double rate, long totalBytes)
    {
        if (!IsTesting || _currentTestMode == TestMode.Upload) return;
        var name = adapter.Name;
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (_downloadPointsByNic.TryGetValue(name, out var pts))
            {
                pts.Add(new ObservablePoint(_stopwatch?.Elapsed.TotalSeconds ?? elapsed, rate));
                var excess = pts.Count - 500;
                if (excess > 0) pts.RemoveAt(0);
            }
        });
    }

    private void OnNicUploadProgress(NetworkAdapterInfo adapter, double elapsed, double rate, long totalBytes)
    {
        if (!IsTesting || _currentTestMode == TestMode.Download) return;
        var name = adapter.Name;
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (_uploadPointsByNic.TryGetValue(name, out var pts))
            {
                pts.Add(new ObservablePoint(_stopwatch?.Elapsed.TotalSeconds ?? elapsed, rate));
                var excess = pts.Count - 500;
                if (excess > 0) pts.RemoveAt(0);
            }
        });
    }

    private void OnNicAdapterRates(NetworkAdapterInfo adapter, double dl, double ul)
    {
        if (!IsTesting) return;
        var name = adapter.Name;
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var item = AllAdapterRates.FirstOrDefault(r => r.Name == name);
            if (item != null) { item.DownloadMbps = dl; item.UploadMbps = ul; }
        });
    }

    private NicQualityState GetNicQuality(NetworkAdapterInfo adapter) =>
        _nicQuality.GetOrAdd(adapter.Id, _ => new NicQualityState { AdapterName = adapter.Name });

    private void OnNicLatency(NetworkAdapterInfo adapter, double latency)
    {
        if (!IsTesting) return;
        var elapsed = _stopwatch?.Elapsed.TotalSeconds ?? 0;
        var state = GetNicQuality(adapter);
        lock (state.Sync)
        {
            if (elapsed >= _options.AverageDelaySec) state.LanSamples.Add(latency);
        }

        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var item = AllAdapterRates.FirstOrDefault(r => r.AdapterId == adapter.Id);
            if (item == null) return;
            item.LatencyMs = latency;
            UpdateMultiNicAggregateQuality();
        });
    }

    private void OnNicWanLatency(NetworkAdapterInfo adapter, double latency)
    {
        if (!IsTesting) return;
        var elapsed = _stopwatch?.Elapsed.TotalSeconds ?? 0;
        var state = GetNicQuality(adapter);
        lock (state.Sync)
        {
            if (elapsed >= _options.AverageDelaySec) state.WanSamples.Add(latency);
        }

        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var item = AllAdapterRates.FirstOrDefault(r => r.AdapterId == adapter.Id);
            if (item == null) return;
            item.WanLatencyMs = latency;
            UpdateMultiNicAggregateQuality();
        });
    }

    private void OnNicJitterRtt(NetworkAdapterInfo adapter, double rtt)
    {
        if (!IsTesting) return;
        var state = GetNicQuality(adapter);
        double jitter;
        lock (state.Sync)
        {
            state.JitterRttSamples.Add(rtt);
            if (state.JitterRttSamples.Count > 50) state.JitterRttSamples.RemoveAt(0);
            jitter = ComputeJitterFromSamples(state.JitterRttSamples);
        }

        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var item = AllAdapterRates.FirstOrDefault(r => r.AdapterId == adapter.Id);
            if (item == null) return;
            if (!double.IsNaN(jitter)) item.JitterMs = jitter;
            UpdateMultiNicAggregateQuality();
        });
    }

    private void UpdateMultiNicAggregateQuality()
    {
        var lanValues = AllAdapterRates.Where(r => r.LatencyMs.HasValue).Select(r => r.LatencyMs!.Value).ToList();
        if (lanValues.Count > 0) LatencyMs = lanValues.Average();

        var wanValues = AllAdapterRates.Where(r => r.WanLatencyMs.HasValue).Select(r => r.WanLatencyMs!.Value).ToList();
        if (wanValues.Count > 0) WanLatencyMs = wanValues.Average();

        var jitterValues = AllAdapterRates.Where(r => r.JitterMs.HasValue).Select(r => r.JitterMs!.Value).ToList();
        JitterMs = jitterValues.Count > 0 ? jitterValues.Max() : null;
    }

    private void ApplyPerNicQuality(List<SpeedTestResult> results, SpeedTestResult aggregate)
    {
        foreach (var r in results)
        {
            var state = FindNicQualityState(r);
            if (state == null) continue;
            lock (state.Sync)
            {
                if (state.LanSamples.Count > 0) r.LatencyMs = state.LanSamples.Average();
                if (state.WanSamples.Count > 0) r.WanLatencyMs = state.WanSamples.Average();
                var nicJitter = ComputeJitterFromSamples(state.JitterRttSamples);
                r.JitterMs = double.IsNaN(nicJitter) ? null : nicJitter;
            }
        }

        var valid = results.Where(r => string.IsNullOrEmpty(r.ErrorMessage)).ToList();
        var validLan = valid.Where(r => r.LatencyMs > 0).ToList();
        aggregate.LatencyMs = validLan.Count > 0 ? validLan.Average(r => r.LatencyMs) : 0;

        var validWan = valid.Where(r => r.WanLatencyMs.HasValue && r.WanLatencyMs.Value > 0).ToList();
        aggregate.WanLatencyMs = validWan.Count > 0 ? validWan.Average(r => r.WanLatencyMs!.Value) : null;

        var validJitter = valid.Where(r => r.JitterMs.HasValue).ToList();
        aggregate.JitterMs = validJitter.Count > 0 ? validJitter.Max(r => r.JitterMs!.Value) : null;

        aggregate.PacketLoss = PacketLossPercent ?? 0;
    }

    private NicQualityState? FindNicQualityState(SpeedTestResult result)
    {
        if (!string.IsNullOrEmpty(result.NetworkAdapterId) &&
            _nicQuality.TryGetValue(result.NetworkAdapterId, out var state))
            return state;

        return _nicQuality.Values.FirstOrDefault(x =>
            string.Equals(x.AdapterName, result.NetworkAdapterName, StringComparison.OrdinalIgnoreCase));
    }

    private static double ComputeJitterFromSamples(IReadOnlyList<double> samples)
    {
        if (samples.Count < 2) return double.NaN;
        var avg = samples.Average();
        return Math.Sqrt(samples.Sum(x => (x - avg) * (x - avg)) / (samples.Count - 1));
    }

    private void OnActiveThreadCount(int count) { if (!IsTesting) return; if (count > _maxActiveThreadCount) _maxActiveThreadCount = count; Application.Current.Dispatcher.InvokeAsync(() => ActiveThreadCount = count); }
    private void OnLatency(double latency) { if (!IsTesting) return; var elapsed = _stopwatch?.Elapsed.TotalSeconds ?? 0; var added = elapsed >= _options.AverageDelaySec; Application.Current.Dispatcher.InvokeAsync(() => LatencyMs = latency); int lanCount; lock (_latencyLock) { if (added) _lanLatencies.Add(latency); lanCount = _lanLatencies.Count; } Logger.Log($"[D-LAN] raw={latency:F1}ms elapsed={elapsed:F1}s added={(added?"YES":"NO")} count={lanCount}"); }

    private double ComputeJitter()
    {
        lock (_latencyLock)
        {
            if (_jitterSamples.Count < 2) return double.NaN;
            var avg = _jitterSamples.Average();
            return Math.Sqrt(_jitterSamples.Sum(x => (x - avg) * (x - avg)) / (_jitterSamples.Count - 1));
        }
    }
    private void OnJitterSample(double rtt)
    {
        if (!IsTesting) return;
        lock (_latencyLock)
        {
            _jitterSamples.Add(rtt);
            if (_jitterSamples.Count > 50) _jitterSamples.RemoveAt(0);
        }
        var j = ComputeJitter();
        JitterMs = double.IsNaN(j) ? null : j;
        int jitterCount;
        lock (_latencyLock) { jitterCount = _jitterSamples.Count; }
        Logger.Log($"[D-JIT] rawRtt={rtt:F1}ms count={jitterCount} jitter={j:F1}");
    }
    private void OnWanLatency(double latency) { if (!IsTesting) return; var elapsed = _stopwatch?.Elapsed.TotalSeconds ?? 0; var added = elapsed >= _options.AverageDelaySec; Application.Current.Dispatcher.InvokeAsync(() => WanLatencyMs = latency); int wanCount; lock (_latencyLock) { if (added) _wanLatencies.Add(latency); wanCount = _wanLatencies.Count; } Logger.Log($"[D-WAN] raw={latency:F1}ms elapsed={elapsed:F1}s added={(added?"YES":"NO")} count={wanCount}"); }
    private void OnPacketLossSample(PacketLossSample sample)
    {
        if (!IsTesting) return;
        Interlocked.Add(ref _packetLossSent, sample.Sent);
        Interlocked.Add(ref _packetLossReceived, sample.Received);
        var sent = Interlocked.Read(ref _packetLossSent);
        var received = Interlocked.Read(ref _packetLossReceived);
        var percent = sent <= 0 ? (double?)null : Math.Max(0, (sent - received) * 100.0 / sent);
        var level = !percent.HasValue || percent.Value <= 0 ? 0 : percent.Value < 5 ? 1 : 2;
        // detail 在 UI 线程计算：资源字典访问必须在 UI 线程
        Logger.Log($"[D-LOSS] batch={sample.Received}/{sample.Sent} ({sample.Method}) total={received}/{sent} loss={percent?.ToString("F1") ?? "--"}%");
        Application.Current.Dispatcher.InvokeAsync(() =>
        {
            PacketLossPercent = percent;
            PacketLossDetail = string.Format(LocalizationService.Get("Metric_PacketLossDetail"), received, sent);
            PacketLossLevel = level;
            OnPropertyChanged(nameof(PacketLossDisplay));
        });
    }
    private void OnTotalBytes(long bytes) { if (!IsTesting) return; Application.Current.Dispatcher.InvokeAsync(() => TotalBytes = bytes); }
    private void OnAverageSpeed(double avg) { if (!IsTesting) return; Application.Current.Dispatcher.InvokeAsync(() => AverageMbps = avg); }
    private void OnAverageDownload(double avg) { if (!IsTesting) return; if (_currentTestMode == TestMode.Upload) return; Application.Current.Dispatcher.InvokeAsync(() => AverageDownloadMbps = avg); }
    private void OnAverageUpload(double avg) { if (!IsTesting) return; if (_currentTestMode == TestMode.Download) return; Application.Current.Dispatcher.InvokeAsync(() => AverageUploadMbps = avg); }
    private void OnAverageTotal(double avg) { if (!IsTesting) return; Application.Current.Dispatcher.InvokeAsync(() => AverageTotalMbps = avg); }

    [RelayCommand]
    private void CancelTest()
    {
        // 前置准备阶段（URL 预探测最长 15s，此时 IsTesting 仍为 false）也受理取消，
        // 否则 Web UI 在此期间发出的停止请求会被静默丢弃。
        if (!IsTesting)
        {
            _preparation?.Cancel();
            return;
        }
        // 不在取消之前泵送 Dispatcher：旧请求不能在嵌套消息循环中误停下一次测速。
        _elapsedTimer?.Stop();
        SetStatus("Launch_Cancelled");
        _cts?.Cancel();
    }

    /// <summary>
    /// 供 Web API 使用：在准备阶段也能请求取消（内部测试钩子）。
    /// </summary>
    internal void RequestTestStopForTest() => CancelTest();

    /// <summary>
    /// 供 Web API 使用：是否存在“已受理但尚未进入运行态”的测速启动请求。
    /// </summary>
    internal bool IsTestStartPending => _preparation != null;

    [RelayCommand]
    private void OpenHistory()
    {
        var vm = _pageFactory.CreateHistory();
        CurrentPage = new Views.HistoryPage { DataContext = vm };
    }

    [RelayCommand]
    private void OpenSettings()
    {
        var vm = _pageFactory.CreateSettings();
        vm.CloseRequested += ClosePage;
        CurrentPage = new Views.SettingsPage { DataContext = vm };
    }

    [RelayCommand]
    private void OpenWebServer()
    {
        var vm = _pageFactory.CreateWebServer();
        vm.CloseRequested -= ClosePage;
        vm.CloseRequested += ClosePage;
        CurrentPage = new Views.WebServerPage { DataContext = vm };
    }

    [RelayCommand]
    private void OpenAbout()
    {
        CurrentPage = new Views.AboutPage();
    }

    [RelayCommand]
    private void OpenMore()
    {
        var vm = _pageFactory.CreateMore();
        CurrentPage = new Views.MorePage { DataContext = vm };
    }

    [RelayCommand]
    private void OpenEula()
    {
        CurrentPage = new Views.EulaPage();
    }

    [RelayCommand]
    private void OpenLicenses()
    {
        CurrentPage = new Views.OpenSourceLicensesPage();
    }

    [RelayCommand]
    private void ExportResult()
    {
        if (_lastResult == null)
        {
            SetStatus("Launch_NothingToExport");
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "JSON 文件 (*.json)|*.json",
            Title = "导出测速报告",
            FileName = $"speedtest_{DateTime.Now:yyyyMMdd_HHmmss}.json"
        };
        if (dlg.ShowDialog() == true)
        {
            try
            {
                object payload;
                if (_lastMultiNicResults != null && _lastMultiNicResults.Count > 0)
                {
                    payload = new
                    {
                        Aggregate = _lastResult,
                        BatchId = _lastResult?.BatchId,
                        NicResults = _lastMultiNicResults
                    };
                }
                else
                {
                    payload = _lastResult!;
                }
                var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(dlg.FileName, json);
                SetStatus("Launch_Exported", dlg.FileName);
            }
            catch (Exception ex)
            {
                SetStatus("Launch_ExportFailed", ex.Message);
            }
        }
    }

    [RelayCommand]
    private void OpenProfileConfig()
    {
        var vm = _pageFactory.CreateProfile();
        CurrentPage = new Views.ProfileConfigPage { DataContext = vm };
        RefreshProfiles();
    }

    private List<NetworkAdapterInfo> GetSelectedAdapters() =>
        AdapterSelectionItems.Where(x => x.IsSelected).Select(x => x.Adapter).ToList();
    // ==================== 辅助方法 ====================

    private void UpdateUrlSelectionItems(Func<string, bool>? isSelected = null)
    {
        // 一次性应用勾选状态，避免先显示“缺少地址”，再为每条地址触发一次校验。
        if (SelectedProfile != null)
            UrlSelectionItems = new ObservableCollection<UrlSelectionItem>(
                SelectedProfile.DownloadUrls.Select(u => new UrlSelectionItem { Url = u, IsSelected = isSelected?.Invoke(u) ?? true }));
        else
            UrlSelectionItems = new ObservableCollection<UrlSelectionItem>();
    }

    public void RefreshProfilesForWeb() => RefreshProfiles();

    private void RefreshProfiles()
    {
        var previousSelectedUrls = UrlSelectionItems
            .Where(x => x.IsSelected)
            .Select(x => x.Url)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previousUrls = UrlSelectionItems.Select(x => x.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var profiles = _profileService.GetAllProfiles();
        var previousId = SelectedProfile?.Id;
        Profiles = new ObservableCollection<SpeedTestProfile>(profiles);

        var sameProfile = previousId != null
            ? Profiles.FirstOrDefault(p => p.Id == previousId)
            : null;
        var target = sameProfile ?? Profiles.FirstOrDefault();

        _suppressDefaultUrlSelection = true;
        try
        {
            SelectedProfile = target;
        }
        finally
        {
            _suppressDefaultUrlSelection = false;
        }

        var preserveSelection = sameProfile != null && previousUrls.Count > 0;
        UpdateUrlSelectionItems(url => !preserveSelection || previousSelectedUrls.Contains(url) || !previousUrls.Contains(url));
    }

    private async Task RefreshHistoryAsync()
    {
        var records = await Task.Run(() => _dataService.GetRecords(1, 20));
        RecentRecords.Clear();
        foreach (var r in records) RecentRecords.Add(r);
    }

    // ==================== IAppHost（网页层接口，P1-2） ====================

    /// <summary>
    /// F-09：状态快照。所有 ViewModel 集合（AllAdapterRates / AdapterSelectionItems）必须在 UI 线程内
    /// 一次性投影为普通数组，避免与 UI 线程并发枚举 ObservableCollection；UI 不可用/超时返回 null，
    /// 由分派层回退到降级快照。
    /// </summary>
    WebStatusSnapshot? IAppHost.GetStatus(int port)
    {
        return UiThread.Invoke(() => new WebStatusSnapshot
        {
            Running = IsTesting,
            Status = StatusText,
            ElapsedSeconds = ElapsedSeconds,
            DownloadMbps = DownloadMbps,
            UploadMbps = UploadMbps,
            TotalMbps = TotalRateMbps,
            AverageMbps = AverageMbps,
            AverageDownloadMbps = AverageDownloadMbps,
            AverageUploadMbps = AverageUploadMbps,
            AverageTotalMbps = AverageTotalMbps,
            LatencyMs = LatencyMs,
            WanLatencyMs = WanLatencyMs,
            JitterMs = JitterMs,
            PacketLossPercent = PacketLossPercent,
            PacketLossSent = PacketLossSent,
            PacketLossReceived = PacketLossReceived,
            TotalBytes = TotalBytes,
            ActiveThreads = ActiveThreadCount,
            AdapterMetrics = AllAdapterRates.Select(r => new WebAdapterMetric
            {
                AdapterId = r.AdapterId,
                AdapterName = r.Name,
                IpAddress = r.IpAddress,
                LatencyMs = r.LatencyMs,
                WanLatencyMs = r.WanLatencyMs,
                JitterMs = r.JitterMs
            }).ToArray(),
            PacketLossScope = "global",
            ServerPort = port,
            ServerUrl = $"http://127.0.0.1:{port}",
            SelectedAdapters = AdapterSelectionItems.Where(x => x.IsSelected).Select(x => x.Adapter.Id).ToArray(),
            CurrentProfile = SelectedProfile?.Name,
            RecentResult = HasRecentResult
                ? new WebRecentResult
                {
                    DownloadMbps = RecentDownloadMbps,
                    UploadMbps = RecentUploadMbps,
                    LatencyMs = RecentLatencyMs
                }
                : null
        });
    }

    /// <summary>网卡列表（含勾选状态）；UI 线程不可用时返回空列表。</summary>
    IReadOnlyList<WebAdapterView> IAppHost.GetAdapters()
    {
        var list = UiThread.Invoke(() =>
        {
            var selectedIds = AdapterSelectionItems
                .Where(x => x.IsSelected)
                .Select(x => x.Adapter.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return Adapters.Select(a => new WebAdapterView
            {
                Id = a.Id,
                Name = a.Name,
                Description = a.Description,
                Ip = a.IPAddress,
                Gateway = a.Gateway,
                Mac = a.MacAddress,
                Type = a.TypeName,
                Status = a.StatusText,
                LinkSpeedBps = a.LinkSpeedBps,
                Selected = selectedIds.Contains(a.Id)
            }).ToList();
        });

        return list ?? new List<WebAdapterView>();
    }

    /// <summary>应用网卡勾选；UI 线程不可用/超时返回 false。</summary>
    bool IAppHost.ApplyAdapterSelection(IReadOnlyList<string> ids)
    {
        return UiThread.Invoke(() =>
        {
            foreach (var item in AdapterSelectionItems)
                item.IsSelected = ids.Contains(item.Adapter.Id);
        });
    }

    /// <summary>UI 线程仅负责发起命令，异步等待属于本次调用的准备结果，而不是整个测速任务。</summary>
    async Task<WebTestStartOutcome> IAppHost.StartTestAsync(TestMode mode, IReadOnlyList<string> adapterIds,
        IReadOnlyList<string> urls, CancellationToken ct)
    {
        using var dispatch = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = dispatch.Token;
        Task<WebTestStartOutcome>? confirmation = null;

        var applied = UiThread.Invoke(() =>
        {
            if (IsBusy)
            {
                confirmation = Task.FromResult(WebTestStartOutcome.AlreadyRunning);
                return;
            }

            if (adapterIds.Count > 0)
            {
                foreach (var item in AdapterSelectionItems)
                    item.IsSelected = adapterIds.Contains(item.Adapter.Id);
            }

            if (urls.Count > 0)
            {
                if (mode == TestMode.Upload && SelectedProfile != null)
                {
                    SelectedProfile.UploadUrls = urls.ToList();
                    NotifyProfileValidation();
                }
                else
                {
                    if (SelectedProfile != null) SelectedProfile.DownloadUrls = urls.ToList();
                    UrlSelectionItems = new ObservableCollection<UrlSelectionItem>(
                        urls.Select(u => new UrlSelectionItem { Url = u, IsSelected = true }));
                }
            }

            var command = GetStartCommand(mode);
            confirmation = command.CanExecute(null)
                ? StartApiCommandAsync(() => command.ExecuteAsync(null), token)
                : Task.FromResult(WebTestStartOutcome.DidNotStart);
        }, token);

        if (!applied || confirmation == null)
        {
            dispatch.Cancel();
            return WebTestStartOutcome.UiUnavailable;
        }
        return await confirmation.ConfigureAwait(false);
    }

    internal Task<WebTestStartOutcome> StartApiCommandAsync(Func<Task> execute, CancellationToken ct)
    {
        if (IsBusy) return Task.FromResult(WebTestStartOutcome.AlreadyRunning);
        if (ct.IsCancellationRequested) return Task.FromResult(WebTestStartOutcome.DidNotStart);
        MarkApiInitiatedTest(ct);
        var api = _apiStart!;
        _ = ObserveCommandAsync();
        return api.Confirmation.Task;

        async Task ObserveCommandAsync()
        {
            try { await execute(); }
            catch (Exception ex) { Logger.Log($"API test command failed: {ex}"); }
            finally
            {
                // 未选网卡等前置校验可在进入准备阶段前直接返回；旧命令不能清掉新请求的标记。
                api.Reject();
                if (ReferenceEquals(_apiStart, api) && !IsBusy) ClearApiInitiatedTest();
            }
        }
    }

    /// <summary>停止/取消测速；UI 线程不可用/超时返回 false。</summary>
    Task<bool> IAppHost.StopTestAsync(CancellationToken ct)
    {
        var applied = UiThread.Invoke(() =>
        {
            // 运行态与前置于准备阶段的启动请求都要能取消，否则停止请求会被静默忽略。
            RequestTestStopForTest();
        }, ct);

        return Task.FromResult(applied);
    }

    /// <summary>清除「API 发起」标记（在 UI 线程上复位）。</summary>
    void IAppHost.ClearApiInitiatedTest() => UiThread.Invoke(() =>
    {
        if (!IsBusy) ClearApiInitiatedTest();
    });

    /// <summary>应用主题/语言（REST 设置写入用）；UI 线程不可用/超时返回 false。</summary>
    bool IAppHost.ApplyAppearance(ThemeMode? theme, LanguageMode? language)
    {
        if (!theme.HasValue && !language.HasValue) return true;

        return UiThread.Invoke(() =>
        {
            if (theme.HasValue)
            {
                ThemeService.Apply(theme.Value);
                ThemeService.Save(theme.Value);
            }

            if (language.HasValue)
            {
                LocalizationService.Apply(language.Value);
                LocalizationService.Save(language.Value);
            }
        });
    }
}

/// <summary>
/// URL 选择项（用于 CheckBox 绑定）
/// </summary>
public partial class UrlSelectionItem : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// URL 的简短显示名
    /// </summary>
    public string DisplayHost
    {
        get
        {
            try { return new Uri(Url).Host; }
            catch { return Url; }
        }
    }
}

/// <summary>
/// 单张网卡的质量指标累计状态。
/// </summary>
internal sealed class NicQualityState
{
    public string AdapterName { get; set; } = "";

    public object Sync { get; } = new();

    public List<double> LanSamples { get; } = new();

    public List<double> WanSamples { get; } = new();

    public List<double> JitterRttSamples { get; } = new();
}


/// <summary>
/// 网卡勾选项（多网卡同时测速用）
/// </summary>
public partial class AdapterSelectionItem : ObservableObject
{
    public NetworkAdapterInfo Adapter { get; set; } = new();

    public string Name => Adapter.Name;

    public string? IPAddress => Adapter.IPAddress;

    public bool IsVirtual => Adapter.IsVirtual;

    public string KindText => LocalizationService.Get(IsVirtual ? "Launch_Virtual" : "Launch_Physical");

    internal void RefreshLanguage() => OnPropertyChanged(nameof(KindText));

    [ObservableProperty]
    private bool _isSelected = true;
}
/// <summary>
/// 网卡实时速率条目
/// </summary>
public partial class AdapterRateItem : ObservableObject
{
    public string AdapterId { get; set; } = "";

    public string Name { get; set; } = "";

    public bool IsVirtual { get; set; }

    public string KindText => LocalizationService.Get(IsVirtual ? "Launch_Virtual" : "Launch_Physical");

    internal void RefreshLanguage()
    {
        OnPropertyChanged(nameof(KindText));
        StatusText = LocalizationService.Get("Launch_Testing");
    }

    [ObservableProperty] private double? _latencyMs;

    [ObservableProperty] private double? _wanLatencyMs;

    [ObservableProperty] private double? _jitterMs;

    public string? IpAddress { get; set; }

    [ObservableProperty]
    private string _statusText = "待测";

    [ObservableProperty]
    private double _downloadMbps;

    [ObservableProperty]
    private double _uploadMbps;
}
