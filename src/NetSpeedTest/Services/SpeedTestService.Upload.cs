using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using NetSpeedTest.Models;

namespace NetSpeedTest.Services;

public partial class SpeedTestService
{
    private static byte[] CreateUploadPayload()
    {
        var payload = new byte[64 * 1024];
        Random.Shared.NextBytes(payload);
        return payload;
    }

    internal static async Task SendUploadAsync(HttpClient http, string url, byte[] payload, CancellationToken ct)
    {
        using var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        using var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        ct.ThrowIfCancellationRequested();
        resp.EnsureSuccessStatusCode();
    }

    public async Task<SpeedTestResult> RunUploadTestAsync(
        List<string> urls, int threadCount, List<NetworkAdapterInfo> adapters, string profileName,
        string? gateway = null,
        Action<double, double, long>? onDownloadProgress = null, Action<double, double, long>? onUploadProgress = null,
        Action<string, double, double>? onAdapterRates = null, Action<int>? onActiveThreadCount = null,
        Action<double>? onLatency = null, Action<double>? onWanLatency = null, Action<double>? onJitter = null,
        Action<double>? onAverageDownload = null, Action<double>? onAverageUpload = null, Action<double>? onAverageTotal = null,
        Action<long>? onTotalBytes = null, Action<PacketLossSample>? onPacketLoss = null,
        int adaptiveThreadCap = 0,
        CancellationToken ct = default, HttpClient? client = null)
    {
        if (urls.Count == 0) throw new ArgumentException("URL 列表不能为空");
        if (adapters == null || adapters.Count == 0) throw new ArgumentException("至少需要一个活跃网卡");
        threadCount = Math.Clamp(threadCount, 2, 1024);
        ct.ThrowIfCancellationRequested();
        var overall = Stopwatch.StartNew(); int activeThreads = 0;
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
        var workerCount = useAdaptive ? adaptiveMaxBase : threadCount;
        var startThreads = useAdaptive ? Math.Clamp(_options.AdaptiveStartThreads, 1, adaptiveMaxBase) : 0;
        AdaptiveController? adaptive = useAdaptive
            ? new AdaptiveController(adaptiveMaxBase, startThreads, _options.TestTimeoutSec, onActiveThreadCount)
            : null;
        using var semaphore = new SemaphoreSlim(workerCount, workerCount);

        var nicMonitorUpload = StartNicMonitor(overall, internalCts.Token, adapters, traffic,
            onDownloadProgress, onUploadProgress, onAdapterRates, onAverageDownload, onAverageUpload,
            onAverageTotal, null, onTotalBytes, uploadAdaptive: adaptive, mode: TestMode.Upload);
        var sourceIp = adapters.Count == 1 ? GetAdapterSourceIp(adapters) : null;
        var gwUploadTasks = StartGatewayAndWanLatency(gateway, ctLinked, onLatency, onWanLatency, onJitter, onPacketLoss, sourceIp, http);

        var upload = new DirectionRequests(TestMode.Upload, urls, http, traffic, timeoutCts.Token);

        var tasks = new List<Task>(); var rampBatch = Math.Max(1, threadCount / 256);
        if (adaptive != null)
        {
            adaptive.StartWorkers(ctLinked, upload.RunAsync);
        }
        else
        {
            for (int i = 0; i < threadCount; i++)
            {
                var idx = i;
                if (ct.IsCancellationRequested) break;

                tasks.Add(Task.Run(async () =>
                {
                    try { await semaphore.WaitAsync(ctLinked); } catch { return; }
                    var c = Interlocked.Increment(ref activeThreads);
                    try
                    {
                        onActiveThreadCount?.Invoke(c);
                        while (!ctLinked.IsCancellationRequested)
                        {
                            try { await upload.RunAsync(idx, ctLinked); }
                            catch (OperationCanceledException) { break; }
                        }
                    }
                    finally
                    {
                        try { semaphore.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
                        onActiveThreadCount?.Invoke(Interlocked.Decrement(ref activeThreads));
                    }
                }));

                if (_options.ThreadRampUpMs > 0 && (i + 1) % rampBatch == 0 && i + 1 < threadCount)
                {
                    try { await Task.Delay(_options.ThreadRampUpMs, ctLinked); } catch { break; }
                }
            }
        }
        try
        {
            if (adaptive != null) await adaptive.WaitAsync();
            await Task.WhenAll(tasks);
        }
        finally
        {
            overall.Stop();
            internalCts.Cancel();
            await Task.WhenAll(gwUploadTasks.gatewayTask ?? Task.CompletedTask, gwUploadTasks.wanTask, gwUploadTasks.jitterTask, gwUploadTasks.lossTask, nicMonitorUpload);
        }
        ct.ThrowIfCancellationRequested();
        return BuildResult(traffic, overall.Elapsed.TotalSeconds, profileName, adapters,
            adaptive != null ? Math.Max(1, adaptive.Peak) : threadCount, upload: upload);
    }
}
