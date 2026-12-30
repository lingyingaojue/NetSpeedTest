using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Contracts;
using NetSpeedTest.Services.Web;
using NetSpeedTest.Storage;
using NetSpeedTest.Tests.Support;

namespace NetSpeedTest.Tests;

/// <summary>
/// WebApiDispatcher 的无头测试替身：假 IAppHost / 假 IWebServerControl，
/// 以及一个用临时目录建真实 DataService / ProfileService / SettingsStore 的上下文。
/// 不写 %LOCALAPPDATA%，也不依赖 WPF Application。
/// </summary>
internal sealed class FakeAppHost : IAppHost
{
    public bool IsTesting { get; set; }

    public WebStatusSnapshot? Status { get; set; }

    /// <summary>模拟快照采集内部炸掉（用于 500 分支断言）。</summary>
    public bool ThrowOnGetStatus { get; set; }

    public List<WebAdapterView> Adapters { get; } = new();

    public bool ApplySelectionResult { get; set; } = true;

    public List<string> LastAppliedAdapterIds { get; } = new();

    public WebTestStartOutcome StartOutcome { get; set; } = WebTestStartOutcome.Started;

    /// <summary>Started 时是否把 IsTesting 翻开（模拟命令真的进入运行态）。</summary>
    public bool MarkRunningOnStart { get; set; } = true;

    public bool StopResult { get; set; } = true;

    public int ClearApiInitiatedCalls { get; private set; }

    public TestMode? LastStartMode { get; private set; }

    public List<string> LastStartAdapterIds { get; } = new();

    public List<string> LastStartUrls { get; } = new();

    public WebStatusSnapshot? GetStatus(int port)
    {
        if (ThrowOnGetStatus) throw new InvalidOperationException("internal detail: adapter snapshot failed at C:\\secret\\path");
        return Status;
    }

    public IReadOnlyList<WebAdapterView> GetAdapters() => Adapters;

    public bool ApplyAdapterSelection(IReadOnlyList<string> ids)
    {
        LastAppliedAdapterIds.Clear();
        LastAppliedAdapterIds.AddRange(ids);
        return ApplySelectionResult;
    }

    public Task<WebTestStartOutcome> StartTestAsync(TestMode mode, IReadOnlyList<string> adapterIds,
        IReadOnlyList<string> urls, CancellationToken ct)
    {
        LastStartMode = mode;
        LastStartAdapterIds.Clear();
        LastStartAdapterIds.AddRange(adapterIds);
        LastStartUrls.Clear();
        LastStartUrls.AddRange(urls);

        if (StartOutcome == WebTestStartOutcome.Started && MarkRunningOnStart) IsTesting = true;
        return Task.FromResult(StartOutcome);
    }

    public Task<bool> StopTestAsync(CancellationToken ct)
    {
        if (StopResult) IsTesting = false;
        return Task.FromResult(StopResult);
    }

    public void ClearApiInitiatedTest() => ClearApiInitiatedCalls++;

    public bool AppearanceResult { get; set; } = true;

    public Queue<bool> AppearanceResults { get; } = new();

    public List<(ThemeMode? Theme, LanguageMode? Language)> AppearanceCalls { get; } = new();

    public bool ApplyAppearance(ThemeMode? theme, LanguageMode? language)
    {
        AppearanceCalls.Add((theme, language));
        return AppearanceResults.Count > 0 ? AppearanceResults.Dequeue() : AppearanceResult;
    }
}

internal sealed class FakeWebServerControl : IWebServerControl
{
    public bool Enabled { get; set; }

    public int CurrentPort { get; set; } = 8080;

    public WebServerPortMode PortMode { get; set; } = WebServerPortMode.Auto;

    public int CustomPort { get; set; } = 8080;

    public bool AllowLanAccess { get; set; } = true;

    public bool LanReady { get; set; }

    public bool AclReady { get; set; }

    public bool FirewallReady { get; set; }

    public string LanError { get; set; } = "";

    public IReadOnlyList<WebServerBindingView> Bindings { get; set; } = Array.Empty<WebServerBindingView>();

    public bool EnableResult { get; set; } = true;

    public int EnableCalls { get; private set; }

    public int DisableAfterResponseCalls { get; private set; }

    public int RefreshBindingsCalls { get; private set; }

    public bool Enable()
    {
        EnableCalls++;
        if (EnableResult) Enabled = true;
        return EnableResult;
    }

    public void DisableAfterResponse() => DisableAfterResponseCalls++;

    public void RefreshBindingsIfStale() => RefreshBindingsCalls++;
}

/// <summary>一次分派测试的完整上下文（临时目录 + 真服务 + 假宿主/假服务器）。</summary>
internal sealed class WebApiTestContext : IDisposable
{
    public static readonly JsonSerializerOptions CamelCaseJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly string _dbPath;

    public WebApiTestContext()
    {
        Temp = TestPaths.CreateTempDirectory("nst-api-");
        Paths = new AppPaths(Temp.Path);
        _dbPath = Path.Combine(Temp.Path, "api.db");

        Data = new DataService(_dbPath);
        Data.Initialize();
        Profiles = new ProfileService($"Data Source={_dbPath}");
        Store = new SettingsStore(Paths);

        Dispatcher = new WebApiDispatcher(Host, Profiles, Data, Options, Server, Store);
    }

    public TempDirectory Temp { get; }

    public AppPaths Paths { get; }

    public FakeAppHost Host { get; } = new();

    public FakeWebServerControl Server { get; } = new();

    public SpeedTestOptions Options { get; } = new();

    public DataService Data { get; }

    public ProfileService Profiles { get; }

    public SettingsStore Store { get; }

    public WebApiDispatcher Dispatcher { get; }

    public Task<WebApiResponse> DispatchAsync(
        string method,
        string path,
        string body = "",
        IReadOnlyDictionary<string, string>? query = null,
        bool loopback = true,
        bool remoteAllowed = true,
        string? token = null)
        => Dispatcher.DispatchAsync(
            new WebApiRequest(method, path, query, body, loopback, remoteAllowed, token),
            CancellationToken.None);

    public static JsonElement JsonOf(object? payload) => JsonSerializer.SerializeToElement(payload, CamelCaseJson);

    public static HashSet<string> KeysOf(JsonElement element)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject()) keys.Add(property.Name);
        return keys;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Temp.Dispose();
    }
}
