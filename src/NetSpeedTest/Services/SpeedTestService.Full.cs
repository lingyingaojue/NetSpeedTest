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
        if (!hasDl) return await RunUploadTestAsync(ulUrls, threadCount, adapters, profileName, gateway, onDownloadProgress, onUploadProgress, onAdapterRates, onActiveThreadCount, onLatency, onWanLatency, onJitter, onAverageDownload, onAverageUpload, onAverageTotal, onTotalBytes, onPacketLoss, adaptiveThreadCap, ct, client);
        if (!hasUl) return await RunMultiUrlTestAsync(dlUrls, threadCount, adapters, profileName, gateway, null, onDownloadProgress, onUploadProgress, onAdapterRates, onActiveThreadCount, onLatency, onWanLatency, onJitter, onPacketLoss: onPacketLoss, adaptiveThreadCap: adaptiveThreadCap, onAverageDownload: onAverageDownload, onAverageUpload: onAverageUpload, onAverageTotal: onAverageTotal, onTotalBytes: onTotalBytes, ct: ct, client: client);

        threadCount = Math.Clamp(threadCount, 2, 1024);
        var overall = Stopwatch.StartNew(); int activeThreads = 0;
        var nicState = new NicState(); var bytesDl = new LongRef();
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
        int dlAdaptiveActive = 0, ulAdaptiveActive = 0, combinedActivePeak = 0;
        var activeLock = new object();
        void ReportAdaptiveActive(int direction, int count)
        {
            int total;
            lock (activeLock)
            {
                if (direction == 0) dlAdaptiveActive = count; else ulAdaptiveActive = count;
                total = dlAdaptiveActive + ulAdaptiveActive;
                if (total > combinedActivePeak) combinedActivePeak = total;
            }
            onActiveThreadCount?.Invoke(total);
        }

        AdaptiveController? downloadAdaptive = null, uploadAdaptive = null;
        if (useAdaptive)
        {
            var (startDl, startUl) = SplitAdaptiveStartThreads(_options.AdaptiveStartThreads, adaptiveMaxBase);
            downloadAdaptive = new AdaptiveController(adaptiveMaxBase, startDl, _options.TestTimeoutSec, c => ReportAdaptiveActive(0, c));
            uploadAdaptive = new AdaptiveController(adaptiveMaxBase, startUl, _options.TestTimeoutSec, c => ReportAdaptiveActive(1, c));
        }
        using var semaphore = new SemaphoreSlim(threadCount, threadCount);

        var nicMonitorFull = StartNicMonitor(overall, ctLinked, adapters, nicState, onDownloadProgress, onUploadProgress, onAdapterRates, onAverageDownload, onAverageUpload, onAverageTotal, null, bytesDl, onTotalBytes, tc: threadCount, downloadAdaptive: downloadAdaptive, uploadAdaptive: uploadAdaptive);
        var sourceIp = isAdapterBound ? GetAdapterSourceIp(adapters) : null;
        var gwFullTasks = StartGatewayAndWanLatency(gateway, ctLinked, onLatency, onWanLatency, onJitter, onPacketLoss, sourceIp, http);

        var rng = new Random(Guid.NewGuid().GetHashCode()); var buf = new byte[64 * 1024]; rng.NextBytes(buf);
        var dlBalancer = new UrlBalancer(dlUrls, useFastestAfterProbe: true);
        var ulBalancer = new UrlBalancer(ulUrls, useFastestAfterProbe: false);
        async Task RunOneFullAsync(bool isDl, string url, CancellationToken requestCt)
        {
            try
            {
                if (isDl)
                {
                    using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
                    headerCts.CancelAfter(TimeSpan.FromSeconds(10));
                    // F-05：手动跟随重定向，逐跳校验目标为公网地址。
                    using var resp = await SendWithValidatedRedirectsAsync(
                        http, url, TimeSpan.FromSeconds(10), headerCts.Token);
                    resp.EnsureSuccessStatusCode();
                    await using var s = await resp.Content.ReadAsStreamAsync(requestCt);
                    var b = ArrayPool<byte>.Shared.Rent(64 * 1024);
                    try
                    {
                        while (!requestCt.IsCancellationRequested)
                        {
                            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
                            readCts.CancelAfter(TimeSpan.FromSeconds(15));
                            var r = await s.ReadAsync(b.AsMemory(0, 64 * 1024), readCts.Token);
                            if (r == 0) break;
                            Interlocked.Add(ref bytesDl.Value, r);
                        }
                        dlBalancer.ReportSuccess(url, 0, 0);
                    }
                    finally { ArrayPool<byte>.Shared.Return(b); }
                }
                else
                {
                    using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestCt, timeoutCts.Token);
                    // 非 2xx（4xx/5xx）不代表上传成功，必须显式校验，否则会把失败算作成功吞吐。
                    await SendUploadAsync(http, url, buf, linked.Token);
                    ulBalancer.ReportSuccess(url, 0, 0);
                }
            }
            catch (OperationCanceledException)
            {
                if (!requestCt.IsCancellationRequested)
                {
                    if (isDl) dlBalancer.ReportTimeout(url); else ulBalancer.ReportTimeout(url);
                }
                throw;
            }
            catch
            {
                if (isDl) dlBalancer.ReportFailure(url); else ulBalancer.ReportFailure(url);
                await Task.Delay(500, requestCt);
            }
        }

        var tasks = new List<Task>(); var rampBatch = Math.Max(1, threadCount / 256);
        if (downloadAdaptive != null)
        {
            downloadAdaptive.StartWorkers(ctLinked, (workerId, requestCt) =>
                RunOneFullAsync(true, dlBalancer.GetUrlForWorker(workerId), requestCt));
        }
        if (uploadAdaptive != null)
        {
            uploadAdaptive.StartWorkers(ctLinked, (workerId, requestCt) =>
                RunOneFullAsync(false, ulBalancer.GetUrlForWorker(workerId), requestCt));
        }
        else
        {
            for (int i = 0; i < threadCount; i += 2)
            {
                if (ct.IsCancellationRequested) break;

                for (int j = 0; j < 2; j++)
                {
                    int idx = i + j;
                    if (idx >= threadCount) break;
                    bool isDl = j == 0;

                    tasks.Add(Task.Run(async () =>
                    {
                        try { await semaphore.WaitAsync(ctLinked); } catch { return; }
                        var c = Interlocked.Increment(ref activeThreads);
                        try
                        {
                            onActiveThreadCount?.Invoke(c);
                            while (!ctLinked.IsCancellationRequested)
                            {
                                var currentUrl = isDl ? dlBalancer.GetUrlForWorker(idx) : ulBalancer.GetUrlForWorker(idx);
                                try { await RunOneFullAsync(isDl, currentUrl, ctLinked); }
                                catch (OperationCanceledException) { break; }
                            }
                        }
                        finally
                        {
                            try { semaphore.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
                            onActiveThreadCount?.Invoke(Interlocked.Decrement(ref activeThreads));
                        }
                    }));
                }

                if (_options.ThreadRampUpMs > 0 && (i + 2) % rampBatch == 0 && i + 2 < threadCount)
                {
                    try { await Task.Delay(_options.ThreadRampUpMs, ctLinked); } catch { break; }
                }
            }
        }

        if (downloadAdaptive != null || uploadAdaptive != null) { await Task.WhenAll(downloadAdaptive?.WaitAsync() ?? Task.CompletedTask, uploadAdaptive?.WaitAsync() ?? Task.CompletedTask); }
        await Task.WhenAll(tasks); overall.Stop(); internalCts.Cancel();
        await Task.WhenAll(gwFullTasks.gatewayTask ?? Task.CompletedTask, gwFullTasks.wanTask, gwFullTasks.jitterTask, gwFullTasks.lossTask, nicMonitorFull);
        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        var ts_ = Math.Max(overall.Elapsed.TotalSeconds, 0.1); double dl_, ul_;
        if (nicState.R) { var e = Math.Max(ts_ - _options.AverageDelaySec, 0.1); var drop = _options.CompensationEnabled ? nicState.TotalDropDuration : 0; var adj = Math.Max(e - drop, 0.1); dl_ = Math.Max(0, (nicState.AR - nicState.BR) * 8.0 / (adj * 1_000_000.0)); ul_ = Math.Max(0, (nicState.AS - nicState.BS) * 8.0 / (adj * 1_000_000.0)); }
        else { dl_ = Math.Max(0, (nicState.AR - nicState.FR) * 8.0 / (ts_ * 1_000_000.0)); ul_ = Math.Max(0, (nicState.AS - nicState.FS) * 8.0 / (ts_ * 1_000_000.0)); }
        long dlBytes_ = bytesDl.Value, ulBytes_ = Math.Max(0, nicState.R ? nicState.AS - nicState.BS : nicState.AS - nicState.FS);
        return new SpeedTestResult { Timestamp = DateTime.Now, DownloadMbps = dl_, UploadMbps = ul_, PeakMbps = nicState.PeakRate, LatencyMs = 0, JitterMs = 0, PacketLoss = 0, NodeName = profileName, NetworkAdapterName = string.Join(", ", adapters.Select(a => a.Name ?? "")), BytesDownloaded = dlBytes_, BytesUploaded = ulBytes_, DurationSeconds = ts_, ThreadCount = useAdaptive ? Math.Max(1, combinedActivePeak) : threadCount, UrlDetails = MergeFullUrlDetails(dlBalancer.BuildDetails(), ulBalancer.BuildDetails()) };
    }


    /// <summary>
    /// 创建本次测速使用的 HttpClient。
    /// 单张显式勾选网卡且系统存在其他活动网卡时，绑定该网卡源 IP，避免流量按默认路由从
    /// 其他网卡出去；系统只有一张活动网卡时保持默认路由，兼容单网卡环境。
    /// </summary>
}
