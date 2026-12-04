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

/// <summary>
/// 核心测速引擎（下载/上传/Ping/一键测速 + 多URL并发）
/// </summary>
public partial class SpeedTestService
{
    private readonly HttpClient _httpClient;

    private readonly NetworkInfoService _networkInfo;

    private readonly SpeedTestOptions _options;

    private readonly ConcurrentDictionary<string, IPAddress[]> _dnsCache = new();

    public SpeedTestService(HttpClient httpClient, NetworkInfoService networkInfo, SpeedTestOptions options)
    {
        _httpClient = httpClient;
        _networkInfo = networkInfo;
        _options = options;
    }

    /// <summary>
    /// 多 URL 并发下载测速
    /// </summary>
    /// <param name="urls">要测速的 URL 列表</param>
    /// <param name="threadCount">并发线程数 (1~256)</param>
    /// <param name="adapterName">网卡名称</param>
    /// <param name="profileName">配置名称</param>
    /// <param name="gateway">网关 IP</param>
    /// <param name="adapterId">网卡 ID（用于采集系统级速率）</param>
    /// <param name="onUrlProgress">单 URL 进度回调</param>
    /// <param name="onDownloadProgress">下载/网卡接收速率回调 (seconds, rateMbps, totalBytes)</param>
    /// <param name="onUploadProgress">上传/网卡发送速率回调 (seconds, rateMbps, totalBytes)</param>
    /// <param name="onActiveThreadCount">活跃线程数回调</param>
    /// <param name="onLatency">内网延迟回调</param>
    /// <param name="onWanLatency">外网延迟回调</param>
    /// <param name="onAverageSpeed">10秒后平均网速回调</param>
    /// <param name="ct">取消令牌</param>

    public async Task<SpeedTestResult> RunMultiUrlTestAsync(
        List<string> urls,
        int threadCount,
        List<NetworkAdapterInfo> adapters,
        string profileName,
        string? gateway = null,
        Action<string, string, double, double, long>? onUrlProgress = null,
        Action<double, double, long>? onDownloadProgress = null,
        Action<double, double, long>? onUploadProgress = null,
        Action<string, double, double>? onAdapterRates = null,
        Action<int>? onActiveThreadCount = null,
        Action<double>? onLatency = null,
        Action<double>? onWanLatency = null,
        Action<double>? onJitter = null,
        Action<double>? onAverageSpeed = null,
        Action<double>? onAverageDownload = null,
        Action<double>? onAverageUpload = null,
        Action<double>? onAverageTotal = null,
        Action<long>? onTotalBytes = null,
        Action<PacketLossSample>? onPacketLoss = null,
        int adaptiveThreadCap = 0,
        CancellationToken ct = default,
        HttpClient? client = null)
    {
        if (urls == null || urls.Count == 0)
            throw new ArgumentException("URL 列表不能为空");
        if (adapters == null || adapters.Count == 0)
            throw new ArgumentException("至少需要一个活跃网卡");

        threadCount = Math.Clamp(threadCount, 2, 1024);

        var overall = Stopwatch.StartNew();
        var urlDetails = new List<UrlTestDetail>();
        var allRateSamples = new List<double>();
        var globalLock = new object();
        int activeThreads = 0;
        var totalBytesDownloaded = new LongRef();
        var nicState = new NicState();

        // 内部取消令牌：方法返回时取消所有后台任务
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

        // 信号量控制并发度
        using var semaphore = new SemaphoreSlim(workerCount, workerCount);

        var http = CreateEgressClient(adapters, client, out var isAdapterBound, out var ownsHttpClient);
        using var ownedClient = ownsHttpClient ? http : null;

        var nicMonitorTask = StartNicMonitor(overall, ctLinked, adapters, nicState,
            onDownloadProgress, onUploadProgress, onAdapterRates,
            onAverageDownload, onAverageUpload, onAverageTotal, onAverageSpeed,
            totalBytesDownloaded, onTotalBytes, tc: threadCount, downloadAdaptive: adaptive);

        var sourceIp = isAdapterBound ? GetAdapterSourceIp(adapters) : null;
        var gwTasks = StartGatewayAndWanLatency(gateway, ctLinked, onLatency, onWanLatency, onJitter, onPacketLoss, sourceIp, http);

        var urlBalancer = new UrlBalancer(urls, useFastestAfterProbe: true);

        // 单次下载迭代：先轮转探测所有 URL，之后自动选择最优 URL；超时/失败自动避让
        async Task RunOneDownloadAsync(int workerId, CancellationToken requestCt, CancellationToken globalCt)
        {
            var url = urlBalancer.GetUrlForWorker(workerId);
            var detail = new UrlTestDetail { Url = url, Host = GetHostFromUrl(url) };
            lock (globalLock) { urlDetails.Add(detail); }

            long prevBytes = 0;
            try
            {
                var result = await TestDownloadAsync(url,
                    (elapsed, rate, bytes) =>
                    {
                        long delta = bytes - prevBytes;
                        prevBytes = bytes;
                        if (delta > 0) Interlocked.Add(ref totalBytesDownloaded.Value, delta);
                        detail.BytesDownloaded = bytes;
                        detail.AvgMbps = rate;
                        detail.DurationSeconds = elapsed;
                        onUrlProgress?.Invoke(url, detail.Host, elapsed, rate, bytes);
                    },
                    requestCt, http);
                detail.AvgMbps = result.avgMbps;
                detail.PeakMbps = result.peakMbps;
                detail.BytesDownloaded = result.totalBytes;
                detail.DurationSeconds = result.duration;
                detail.RateHistory = result.history;
                lock (globalLock) { allRateSamples.AddRange(result.history.Select(p => p.RateMbps)); }
                urlBalancer.ReportSuccess(url, result.avgMbps, result.duration);
                Logger.Log($"[D-URL] nic={adapters[0].Name} url={url} ok={result.totalBytes}B {result.avgMbps:F2}Mbps");
            }
            catch (OperationCanceledException)
            {
                if (requestCt.IsCancellationRequested && !globalCt.IsCancellationRequested)
                {
                    detail.IsTrimmed = true;
                    return;
                }

                detail.IsFailed = true;
                detail.ErrorMessage = "URL 请求超时";
                Logger.Log($"[D-URL] nic={adapters[0].Name} url={url} TIMEOUT");
                urlBalancer.ReportTimeout(url);
                await Task.Delay(200, globalCt);
            }
            catch (Exception ex)
            {
                detail.IsFailed = true;
                detail.ErrorMessage = ex.Message;
                Logger.Log($"[D-URL] nic={adapters[0].Name} url={url} FAIL {ex.Message}");
                urlBalancer.ReportFailure(url);
                await Task.Delay(500, globalCt);
            }
        }

        // 线程池：固定模式每线程循环下载；自适应模式由控制器动态放行
        var tasks = new List<Task>(); var rampBatch = Math.Max(1, threadCount / 256);
        if (adaptive != null)
        {
            adaptive.StartWorkers(ctLinked, async (workerId, requestCt) =>
            {
                await RunOneDownloadAsync(workerId, requestCt, ctLinked);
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
                    var current = Interlocked.Increment(ref activeThreads);
                    try
                    {
                        onActiveThreadCount?.Invoke(current);
                        while (!ctLinked.IsCancellationRequested)
                        {
                            try { await RunOneDownloadAsync(idx, ctLinked, ctLinked); }
                            catch (OperationCanceledException) { break; }
                        }
                    }
                    finally
                    {
                        try { semaphore.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
                        current = Interlocked.Decrement(ref activeThreads);
                        onActiveThreadCount?.Invoke(current);
                    }
                }));

                if (_options.ThreadRampUpMs > 0 && (i + 1) % rampBatch == 0 && i + 1 < threadCount)
                {
                    try { await Task.Delay(_options.ThreadRampUpMs, ctLinked); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }

        // 等待所有 URL 测速完成
        if (adaptive != null) { await adaptive.WaitAsync(); }

        await Task.WhenAll(tasks);

        overall.Stop();

        // 汇总结果
        var successful = urlDetails.Where(d => !d.IsFailed).ToList();
        var totalBytes = successful.Sum(d => d.BytesDownloaded);
        var (peakAggMbps, minAggMbps) = allRateSamples.Count > 0 ? (allRateSamples.Max(), allRateSamples.Min()) : (0, 0);

        // 去重：合并同URL多轮明细（线程循环可能多次访问同一URL）
        var dedupedDetails = urlDetails
            .GroupBy(d => d.Url)
            .Select(g =>
            {
                var considered = g.Where(d => !d.IsTrimmed).ToList();
                if (considered.Count == 0) return null;
                var succeeded = considered.Where(d => !d.IsFailed && d.BytesDownloaded > 0).ToList();
                var first = considered[0];
                return new UrlTestDetail
                {
                    Url = first.Url,
                    Host = first.Host,
                    AvgMbps = succeeded.Count > 0 ? succeeded.Average(d => d.AvgMbps) : 0,
                    PeakMbps = succeeded.Count > 0 ? succeeded.Max(d => d.PeakMbps) : 0,
                    BytesDownloaded = succeeded.Sum(d => d.BytesDownloaded),
                    DurationSeconds = succeeded.Count > 0 ? succeeded.Sum(d => d.DurationSeconds) : 0,
                    IsFailed = considered.All(d => d.IsFailed),
                    ErrorMessage = considered.FirstOrDefault(d => d.IsFailed)?.ErrorMessage
                };
            })
            .Where(d => d != null)
            .Select(d => d!)
            .ToList();

        // 停止所有后台报告任务
        internalCts.Cancel();
        await Task.WhenAll(gwTasks.gatewayTask ?? Task.CompletedTask, gwTasks.wanTask, gwTasks.jitterTask, gwTasks.lossTask, nicMonitorTask);

        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);

        // 网卡级平均速率
        var totalSec = Math.Max(overall.Elapsed.TotalSeconds, 0.1);
        double nicDlAvg, nicUlAvg;
        if (nicState.R)
        {
            var effSec = Math.Max(totalSec - _options.AverageDelaySec, 0.1);
            var dropSec = _options.CompensationEnabled ? nicState.TotalDropDuration : 0;
            var adjSec = Math.Max(effSec - dropSec, 0.1);
            nicDlAvg = Math.Max(0, (nicState.AR - nicState.BR) * 8.0 / (adjSec * 1_000_000.0));
            nicUlAvg = Math.Max(0, (nicState.AS - nicState.BS) * 8.0 / (adjSec * 1_000_000.0));
        }
        else
        {
            nicDlAvg = Math.Max(0, (nicState.AR - nicState.FR) * 8.0 / (totalSec * 1_000_000.0));
            nicUlAvg = Math.Max(0, (nicState.AS - nicState.FS) * 8.0 / (totalSec * 1_000_000.0));
        }

        return new SpeedTestResult
        {
            Timestamp = DateTime.Now,
            DownloadMbps = nicDlAvg,
            PeakMbps = peakAggMbps,
            UploadMbps = nicUlAvg,
            LatencyMs = 0,
            JitterMs = 0,
            PacketLoss = 0,
            NodeName = profileName,
            NetworkAdapterName = string.Join(", ", adapters.Select(a => a.Name ?? "")),
            BytesDownloaded = totalBytes,
            BytesUploaded = 0,
            DurationSeconds = overall.Elapsed.TotalSeconds,
            ThreadCount = adaptive != null ? Math.Max(1, adaptive.Peak) : threadCount,
            UrlDetails = dedupedDetails
        };
    }

    /// <summary>
    /// 测速准备：DNS 预解析 + HTTP 连接预热
    /// </summary>

    public async Task PrepareUrlsAsync(List<string> urls, CancellationToken ct, Action<int, string> report)
    {
        if (urls.Count == 0) { report(100, ""); return; }

        report(10, "解析测速地址...");
        var hosts = urls.Select(GetHostFromUrl).Distinct().ToList();
        try
        {
            await Task.WhenAll(hosts.Select(h => Task.Run(async () =>
            {
                try { await Dns.GetHostAddressesAsync(h, ct); } catch { }
            }, ct)));
        }
        catch { }
        ct.ThrowIfCancellationRequested();
        report(45, $"{hosts.Count} 个地址已解析");

        report(50, "建立服务器连接...");
        try
        {
            await Task.WhenAll(urls.Select(async url =>
            {
                try
                {
                    using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, cts2.Token);
                    using var req = new HttpRequestMessage(HttpMethod.Head, url);
                    using var _ = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                }
                catch { }
            }));
        }
        catch { }
        ct.ThrowIfCancellationRequested();
        report(85, "连接已建立");

        report(95, "准备就绪");
        try { await Task.Delay(200, ct); } catch { }
        report(100, "");
    }

    // ========== 基础测速方法 ==========

    /// <summary>
    /// 从 URL 提取主机名
    /// </summary>

    private static string GetHostFromUrl(string url)
    {
        try { return new Uri(url).Host; }
        catch { return url; }
    }
}
