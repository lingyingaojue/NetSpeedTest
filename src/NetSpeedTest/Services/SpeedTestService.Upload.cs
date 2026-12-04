using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using NetSpeedTest.Models;
using NetSpeedTest.Services.Net;

namespace NetSpeedTest.Services;

public partial class SpeedTestService
{
    internal static async Task SendUploadAsync(HttpClient http, string url, byte[] payload, CancellationToken ct)
    {
        using var content = new ByteArrayContent(payload);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        using var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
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
        var overall = Stopwatch.StartNew(); int activeThreads = 0; var dummy = new LongRef();
        var nicState = new NicState();
        var http = CreateEgressClient(adapters, client, out var isAdapterBound, out var ownsHttpClient);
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

        var nicMonitorUpload = StartNicMonitor(overall, ctLinked, adapters, nicState, onDownloadProgress, onUploadProgress, onAdapterRates, onAverageDownload, onAverageUpload, onAverageTotal, null, dummy, onTotalBytes, tc: threadCount, uploadAdaptive: adaptive);
        var sourceIp = isAdapterBound ? GetAdapterSourceIp(adapters) : null;
        var gwUploadTasks = StartGatewayAndWanLatency(gateway, ctLinked, onLatency, onWanLatency, onJitter, onPacketLoss, sourceIp, http);

        var rng = new Random(Guid.NewGuid().GetHashCode()); var buf = new byte[64 * 1024]; rng.NextBytes(buf);
        var urlBalancer = new UrlBalancer(urls, useFastestAfterProbe: false);


        async Task RunOneUploadAsync(int workerId, CancellationToken requestCt, CancellationToken globalCt)
        {
            var url = urlBalancer.GetUrlForWorker(workerId);
            try
            {
                using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestCt, timeoutCts.Token);
                // 非 2xx（4xx/5xx）不代表上传成功，必须显式校验，否则会把失败算作成功吞吐。
                await SendUploadAsync(http, url, buf, linked.Token);
                urlBalancer.ReportSuccess(url, 0, 0);
            }
            catch (OperationCanceledException)
            {
                if (requestCt.IsCancellationRequested && !globalCt.IsCancellationRequested)
                {
                    urlBalancer.ReportTimeout(url);
                    await Task.Delay(200, globalCt);
                    return;
                }
                throw;
            }
            catch (Exception ex)
            {
                Logger.Log($"[D-URL] nic={adapters[0].Name} url={url} FAIL {ex.Message}");
                urlBalancer.ReportFailure(url);
                await Task.Delay(500, globalCt);
            }
        }

        var tasks = new List<Task>(); var rampBatch = Math.Max(1, threadCount / 256);
        if (adaptive != null)
        {
            adaptive.StartWorkers(ctLinked, async (workerId, requestCt) =>
            {
                await RunOneUploadAsync(workerId, requestCt, ctLinked);
            });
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
                            try { await RunOneUploadAsync(idx, ctLinked, ctLinked); }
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
        if (adaptive != null) { await adaptive.WaitAsync(); }
        await Task.WhenAll(tasks); overall.Stop(); internalCts.Cancel();
        await Task.WhenAll(gwUploadTasks.gatewayTask ?? Task.CompletedTask, gwUploadTasks.wanTask, gwUploadTasks.jitterTask, gwUploadTasks.lossTask, nicMonitorUpload);
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        var ts = Math.Max(overall.Elapsed.TotalSeconds, 0.1); double dl, ul;
        if (nicState.R) { var e = Math.Max(ts - _options.AverageDelaySec, 0.1); var drop = _options.CompensationEnabled ? nicState.TotalDropDuration : 0; var adj = Math.Max(e - drop, 0.1); dl = Math.Max(0, (nicState.AR - nicState.BR) * 8.0 / (adj * 1_000_000.0)); ul = Math.Max(0, (nicState.AS - nicState.BS) * 8.0 / (adj * 1_000_000.0)); }
        else { dl = Math.Max(0, (nicState.AR - nicState.FR) * 8.0 / (ts * 1_000_000.0)); ul = Math.Max(0, (nicState.AS - nicState.FS) * 8.0 / (ts * 1_000_000.0)); }
        var ulBytes = Math.Max(0, nicState.R ? nicState.AS - nicState.BS : nicState.AS - nicState.FS);
        return new SpeedTestResult { Timestamp = DateTime.Now, DownloadMbps = dl, UploadMbps = ul, PeakMbps = nicState.PeakRate, LatencyMs = 0, JitterMs = 0, PacketLoss = 0, NodeName = profileName, NetworkAdapterName = string.Join(", ", adapters.Select(a => a.Name ?? "")), BytesDownloaded = 0, BytesUploaded = ulBytes, DurationSeconds = ts, ThreadCount = adaptive != null ? Math.Max(1, adaptive.Peak) : threadCount, UrlDetails = urlBalancer.BuildDetails() };
    }

    // ====== 双向测速（下载+上传同时跑） ======
}
