using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Storage;
using System.Collections.ObjectModel;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;

namespace NetSpeedTest.ViewModels;

/// <summary>
/// Web 服务器独立分类页 ViewModel。
/// </summary>
public partial class WebServerViewModel : ObservableObject
{
    private readonly WebServerService _webServer;
    private bool _syncingEnabled;
    private bool _syncingLanAccess;

    [ObservableProperty]
    private bool _enabled;

    [ObservableProperty]
    private bool _allowLanAccess;

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private string _lanStatusText = "";

    [ObservableProperty]
    private string _copyResultText = "";

    [ObservableProperty]
    private ObservableCollection<AdapterAccessBinding> _lanBindings = new();

    [ObservableProperty]
    private ObservableCollection<AdapterSubnetGroup> _lanSubnetGroups = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Url))]
    private int _currentPort = 8080;

    [ObservableProperty]
    private int _portModeIndex;

    [ObservableProperty]
    private int _customPort = 8080;

    public string Url => $"http://127.0.0.1:{CurrentPort}";

    /// <summary>
    /// 用户网页覆盖目录（P2-2）：放在用户数据目录下，覆盖文件优先于随包内嵌页面。
    /// 目录不存在时按内置页面提供服务，不需要预先创建。
    /// </summary>
    public string WwwRootPath => AppPaths.Default.WebOverrideDirectory;

    public IReadOnlyList<string> ApiEndpoints { get; } = new[]
    {
        "GET  /api/status",
        "GET  /api/adapters",
        "POST /api/adapters/select",
        "GET  /api/profiles",
        "POST /api/profiles",
        "GET  /api/history",
        "DELETE /api/history",
        "GET  /api/settings",
        "POST /api/settings",
        "POST /api/test/start",
        "POST /api/test/stop",
        "GET  /api/server"
    };

    public WebServerViewModel(WebServerService webServer)
    {
        _webServer = webServer;
        _enabled = webServer.Enabled;
        _allowLanAccess = webServer.AllowLanAccess;
        _currentPort = webServer.CurrentPort;
        _portModeIndex = webServer.PortMode == WebServerPortMode.Custom ? 1 : 0;
        _customPort = webServer.CustomPort;
        RefreshBindings();
        RefreshStatus();
        RefreshLanStatus();
        _webServer.StateChanged += OnServerStateChanged;
        _webServer.BindingsChanged += OnBindingsChanged;
        LocalizationService.LanguageChanged += OnLanguageChanged;
    }

    partial void OnEnabledChanged(bool value)
    {
        if (_syncingEnabled) return;
        _webServer.SetEnabled(value);
        _webServer.SaveEnabled(value);
        RefreshStatus();
        RefreshLanStatus();
    }

    partial void OnAllowLanAccessChanged(bool value)
    {
        if (_syncingLanAccess) return;
        _webServer.SetAllowLanAccess(value);
        RefreshLanStatus();
    }

    private void OnServerStateChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        if (!dispatcher.CheckAccess())
        {
            dispatcher.InvokeAsync(OnServerStateChanged);
            return;
        }

        _syncingEnabled = true;
        _syncingLanAccess = true;
        Enabled = _webServer.Enabled;
        AllowLanAccess = _webServer.AllowLanAccess;
        CurrentPort = _webServer.CurrentPort;
        PortModeIndex = _webServer.PortMode == WebServerPortMode.Custom ? 1 : 0;
        CustomPort = _webServer.CustomPort;
        _syncingEnabled = false;
        _syncingLanAccess = false;
        RefreshBindings();
        RefreshStatus();
        RefreshLanStatus();
    }

    private void OnBindingsChanged()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        dispatcher.InvokeAsync(() =>
        {
            RefreshBindings();
            RefreshLanStatus();
        });
    }


    private void OnLanguageChanged()
    {
        RefreshStatus();
        RefreshLanStatus();
    }

    [RelayCommand]
    private void ApplyPort()
    {
        try
        {
            var mode = PortModeIndex == 1 ? WebServerPortMode.Custom : WebServerPortMode.Auto;
            _webServer.SetPortMode(mode, CustomPort);
        }
        catch (Exception ex)
        {
            CopyResultText = $"{LocalizationService.Get("WebServer_StartFailed")}: {ex.Message}";
        }
        finally
        {
            RefreshStatus();
            RefreshBindings();
            RefreshLanStatus();
        }
    }
    private void RefreshBindings()
    {
        LanBindings.Clear();
        foreach (var item in _webServer.Bindings)
            LanBindings.Add(item);

        var groups = LanBindings
            .GroupBy(x => x.Subnet, StringComparer.OrdinalIgnoreCase)
            .Select(g => new AdapterSubnetGroup
            {
                Subnet = g.Key,
                Bindings = g.ToList()
            })
            .ToList();

        LanSubnetGroups.Clear();
        foreach (var group in groups)
            LanSubnetGroups.Add(group);
    }
    private void RefreshStatus()
    {
        if (_webServer.Enabled)
        {
            StatusText = $"{LocalizationService.Get("WebServer_Running")} · {Url}";
        }
        else if (!string.IsNullOrWhiteSpace(_webServer.LastError))
        {
            StatusText = $"{LocalizationService.Get("WebServer_StartFailed")}: {_webServer.LastError}";
        }
        else
        {
            StatusText = LocalizationService.Get("WebServer_Stopped");
        }
    }

    private void RefreshLanStatus()
    {
        if (!AllowLanAccess)
        {
            LanStatusText = LocalizationService.Get("WebServer_LanOff");
        }
        else if (!Enabled)
        {
            LanStatusText = LocalizationService.Get("WebServer_LanWaitStart");
        }
        else if (_webServer.LanReady)
        {
            LanStatusText = $"{LocalizationService.Get("WebServer_LanOn")} · {LanSubnetGroups.Count} {LocalizationService.Get("WebServer_LanSegments")}";
        }
        else if (!string.IsNullOrWhiteSpace(_webServer.LanError))
        {
            LanStatusText = $"{LocalizationService.Get("WebServer_LanFailed")}: {_webServer.LanError}";
        }
        else
        {
            LanStatusText = LocalizationService.Get("WebServer_LanFailed");
        }
    }

    [RelayCommand]
    private void OpenBrowser()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            CopyResultText = $"{LocalizationService.Get("WebServer_OpenFailed")}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CopyUrl()
    {
        try
        {
            Clipboard.SetText(Url);
            CopyResultText = LocalizationService.Get("WebServer_Copied");
        }
        catch (Exception ex)
        {
            CopyResultText = $"{LocalizationService.Get("WebServer_CopyFailed")}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CopySubnetAddresses(AdapterSubnetGroup? group)
    {
        if (group == null || group.Bindings.Count == 0) return;

        try
        {
            var urls = group.Bindings
                .Select(b => b.Url)
                .Where(u => !string.IsNullOrWhiteSpace(u))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (urls.Count == 0) return;

            Clipboard.SetText(string.Join(Environment.NewLine, urls));
            CopyResultText = string.Format(
                LocalizationService.Get("WebServer_CopiedSubnet"),
                group.Subnet,
                urls.Count);
        }
        catch (Exception ex)
        {
            CopyResultText = $"{LocalizationService.Get("WebServer_CopyFailed")}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CopyLanAddress(AdapterAccessBinding? binding)
    {
        if (binding == null || string.IsNullOrWhiteSpace(binding.Url)) return;

        try
        {
            Clipboard.SetText(binding.Url);
            CopyResultText = LocalizationService.Get("WebServer_Copied");
        }
        catch (Exception ex)
        {
            CopyResultText = $"{LocalizationService.Get("WebServer_CopyFailed")}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CopyLanAddresses()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine(LocalizationService.Get("WebServer_LanAddresses"));

            foreach (var group in LanSubnetGroups)
            {
                sb.AppendLine();
                sb.AppendLine(group.Subnet);
                foreach (var item in group.Bindings)
                    sb.AppendLine($"{item.AdapterName} · {item.DisplayText} · {item.Url}");
            }

            Clipboard.SetText(sb.ToString().TrimEnd());
            CopyResultText = LocalizationService.Get("WebServer_Copied");
        }
        catch (Exception ex)
        {
            CopyResultText = $"{LocalizationService.Get("WebServer_CopyFailed")}: {ex.Message}";
        }
    }
    [RelayCommand]
    private void OpenWwwRoot()
    {
        try
        {
            var dir = WwwRootPath;
            if (string.IsNullOrWhiteSpace(dir))
            {
                CopyResultText = LocalizationService.Get("WebServer_DirMissing");
                return;
            }

            // 覆盖目录默认不存在：先建出来再打开，用户才有地方放自定义页面。
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            CopyResultText = $"{LocalizationService.Get("WebServer_OpenFailed")}: {ex.Message}";
        }
    }

    [RelayCommand]
    private void Close()
    {
        CloseRequested?.Invoke();
    }

    public event Action? CloseRequested;
}
