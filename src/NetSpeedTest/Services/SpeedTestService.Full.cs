using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using NetSpeedTest.Models;

namespace NetSpeedTest.Services;

public partial class SpeedTestService
{
    public async Task<SpeedTestResult> RunFullTestAsync(
        List<string> dlUrls, List<string> ulUrls, int threadCount, List<NetworkAdapterInfo> adapters, string profileName,
        string? gateway = null,
        Action<double, double, long>? onDownloadProgress = null, Action<double, double, long>? onUploadProgress = null,
        Action<string, double, double>? onAdapterRates = null, Action<int>? onActiveThreadCount = null,
        Action<double>? onLatency = null, Action<double>? onWanLatency = null, Action<double>? onJitter = null,
        Action<double>? onAverageDownload = null, Action<double>? onAverageUpload = null, Action<double>? onAverageTotal = null,
        Action<long>? onTotalBytes = null, Action<PacketLossSample>? onPacketLoss = null,
        int adaptiveThreadCap = 0,
        CancellationToken ct = default, HttpClient? client = null)
    {
        bool hasDl = dlUrls.Count > 0, hasUl = ulUrls.Count > 0;
        if (!hasDl && !hasUl) throw new ArgumentException("无可用测速地址");
        if (adapters == null || adapters.Count == 0) throw new ArgumentException("至少需要一个活跃网卡");
        if (!hasDl) return await RunUploadTestAsync(ulUrls, threadCount, adapters, profileName, gateway, onDownloadProgress, onUploadProgress, onAdapterRates, onActiveThreadCount, onLatency, onWanLatency, onJitter, onAverageDownload, onAverageUpload, onAverageTotal, onTotalBytes, onPacketLoss, adaptiveThreadCap, ct, client);
        if (!hasUl) return await RunMultiUrlTestAsync(dlUrls, threadCount, adapters, profileName, gateway, null, onDownloadProgress, onUploadProgress, onAdapterRates, onActiveThreadCount, onLatency, onWanLatency, onJitter, onPacketLoss: onPacketLoss, adaptiveThreadCap: adaptiveThreadCap, onAverageDownload: onAverageDownload, onAverageUpload: onAverageUpload, onAverageTotal: onAverageTotal, onTotalBytes: onTotalBytes, ct: ct, client: client);

        ct.ThrowIfCancellationRequested();
        threadCount = Math.Clamp(threadCount, 2, 1024);
        var overall = Stopwatch.StartNew();
        var traffic = new TrafficState();
        var http = CreateEgressClient(adapters, client, out _, out var ownsHttpClient);
        using var ownedClient = ownsHttpClient ? http : null;

        using var internalCts = new CancellationTokenSource();
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, _options.TestTimeoutSec)));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, internalCts.Token, timeoutCts.Token);
        var ctLinked = linkedCts.Token;
        var adaptiveMaxBase = _options.AdaptiveThreadsEnabled
            ? (adaptiveThreadCap > 0 ? Math.Max(8, adaptiveThreadCap) : Math.Max(8, GetAutomaticAdaptiveMax()))
            : 0;
        var useAdaptive = adaptiveMaxBase > 0;
        int dlAdaptiveActive = 0, ulAdaptiveActive = 0, combinedActivePeak = 0;
        var activeLock = new object();
        void ReportAdaptiveActive(int direction, int count)
        {
            lock (activeLock)
            {
                if (direction == 0) dlAdaptiveActive = count; else ulAdaptiveActive = count;
                var total = dlAdaptiveActive + ulAdaptiveActive;
                if (total > combinedActivePeak) combinedActivePeak = total;
                onActiveThreadCount?.Invoke(total);
            }
        }

        AdaptiveController? downloadAdaptive = null, uploadAdaptive = null;
        if (useAdaptive)
        {
            var (startDl, startUl) = SplitAdaptiveStartThreads(_options.AdaptiveStartThreads, adaptiveMaxBase);
            downloadAdaptive = new AdaptiveController(adaptiveMaxBase, startDl, _options.TestTimeoutSec, c => ReportAdaptiveActive(0, c));
            uploadAdaptive = new AdaptiveController(adaptiveMaxBase, startUl, _options.TestTimeoutSec, c => ReportAdaptiveActive(1, c));
        }
        var nicMonitorFull = StartNicMonitor(overall, internalCts.Token, adapters, traffic,
            onDownloadProgress, onUploadProgress, onAdapterRates, onAverageDownload, onAverageUpload,
            onAverageTotal, null, onTotalBytes, downloadAdaptive, uploadAdaptive, mode: TestMode.Full);
        var quality = StartQualityMonitoring(adapters, gateway, ctLinked, onLatency, onWanLatency, onJitter, onPacketLoss);

        var download = new DirectionRequests(TestMode.Download, dlUrls, http, traffic, timeoutCts.Token);
        var upload = new DirectionRequests(TestMode.Upload, ulUrls, http, traffic, timeoutCts.Token);

        try
        {
            if (useAdaptive)
            {
                downloadAdaptive!.StartWorkers(ctLinked, download.RunAsync);
                uploadAdaptive!.StartWorkers(ctLinked, upload.RunAsync);
                await Task.WhenAll(downloadAdaptive.WaitAsync(), uploadAdaptive.WaitAsync());
            }
            else
            {
                await RunFixedWorkersAsync(threadCount, download, upload, onActiveThreadCount, ctLinked);
            }
        }
        finally
        {
            overall.Stop();
            internalCts.Cancel();
            await Task.WhenAll(quality, nicMonitorFull);
        }
        ct.ThrowIfCancellationRequested();
        return BuildResult(traffic, overall.Elapsed.TotalSeconds, profileName, adapters,
            useAdaptive ? Math.Max(1, combinedActivePeak) : threadCount, download, upload);
    }
}
