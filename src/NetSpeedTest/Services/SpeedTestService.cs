using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using NetSpeedTest.Models;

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

    // 单向与双向使用相同的请求判定。每个方向独立统计，同一 URL 的 GET 与 POST 不能互相抵消。
    internal sealed class DirectionRequests(TestMode direction, List<string> urls, HttpClient http,
        TrafficState traffic, CancellationToken testDeadline,
        Action<string, string, double, double, long>? onUrlProgress = null)
    {
        private readonly UrlBalancer _balancer = new(urls, useFastestAfterProbe: direction == TestMode.Download);
        private readonly byte[]? _payload = direction == TestMode.Upload ? CreateUploadPayload() : null;
        private readonly Dictionary<string, (long Bytes, double Duration, double Peak)> _downloads =
            new(StringComparer.OrdinalIgnoreCase);

        public async Task RunAsync(int workerId, CancellationToken requestCt)
        {
            var url = _balancer.GetUrlForWorker(workerId);
            try
            {
                if (_payload != null)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestCt);
                    timeout.CancelAfter(TimeSpan.FromSeconds(15));
                    await SendUploadAsync(http, url, _payload, timeout.Token);
                    traffic.RecordAcceptedUpload();
                    _balancer.ReportSuccess(url, 0, 0);
                    return;
                }

                Action<double, double, long>? progress = null;
                if (onUrlProgress != null)
                {
                    var host = GetHostFromUrl(url);
                    progress = (elapsed, rate, bytes) => onUrlProgress(url, host, elapsed, rate, bytes);
                }
                var result = await TestDownloadCoreAsync(url, progress, requestCt, http, traffic, testDeadline);
                _balancer.ReportSuccess(url, result.avgMbps, result.duration);
                lock (_downloads)
                {
                    var prior = _downloads.GetValueOrDefault(url);
                    _downloads[url] = (prior.Bytes + result.totalBytes, prior.Duration + result.duration,
                        Math.Max(prior.Peak, result.peakMbps));
                }
            }
            catch (OperationCanceledException) when (requestCt.IsCancellationRequested)
            {
                // 测速结束、用户取消或自适应缩容：没有请求结果，不能算作超时或成功。
                throw;
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
            {
                _balancer.ReportTimeout(url);
                await Task.Delay(200, requestCt);
            }
            catch (Exception ex)
            {
                _balancer.ReportFailure(url);
                Logger.Log($"[{direction}] url={url} FAIL {ex.Message}");
                await Task.Delay(500, requestCt);
            }
        }

        // 在所有 worker 退出后读取快照，不为未分配或只有取消的 URL 生成明细。
        public List<UrlTestDetail> BuildDetails()
        {
            var details = _balancer.BuildDetails(attemptedOnly: true);
            foreach (var detail in details)
            {
                if (!_downloads.TryGetValue(detail.Url, out var download)) continue;
                detail.BytesDownloaded = download.Bytes;
                detail.DurationSeconds = download.Duration;
                detail.PeakMbps = download.Peak;
                detail.AvgMbps = Mbps(download.Bytes, download.Duration);
            }
            return details;
        }
    }

    // 固定并发每个任务占一个名额。计数与通知须按同一顺序执行，否则较慢的回调
    // 会把已归零的计数覆盖为旧值，使下一批网卡看起来超出预算。
    private async Task RunFixedWorkersAsync(int count, DirectionRequests primary, DirectionRequests? secondary,
        Action<int>? onActive, CancellationToken ct)
    {
        var sync = new object();
        var active = 0;
        void ReportChange(int delta)
        {
            lock (sync)
            {
                active += delta;
                onActive?.Invoke(active);
            }
        }

        async Task RunWorkerAsync(int index, DirectionRequests requests)
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                ReportChange(1);
                while (!ct.IsCancellationRequested)
                    await requests.RunAsync(index, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            finally { ReportChange(-1); }
        }

        var tasks = new List<Task>(count);
        var rampBatch = Math.Max(1, count / 256);
        for (var i = 0; i < count && !ct.IsCancellationRequested; i++)
        {
            int index = i;
            var requests = secondary != null && index % 2 == 1 ? secondary : primary;
            tasks.Add(Task.Run(() => RunWorkerAsync(index, requests)));

            // 双向成对启动，最后一个奇数名额分给下载。
            var started = index + 1;
            if (secondary != null && started % 2 != 0) continue;
            if (_options.ThreadRampUpMs > 0 && started % rampBatch == 0 && started < count)
            {
                try { await Task.Delay(_options.ThreadRampUpMs, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            }
        }
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    internal sealed class MeasurementCancelledException(List<SpeedTestResult> results, CancellationToken token)
        : OperationCanceledException(token)
    {
        internal List<SpeedTestResult> Results { get; } = results;
    }

    private static SpeedTestResult BuildResult(CancellationToken ct, TrafficState traffic, double elapsed, string profileName,
        List<NetworkAdapterInfo> adapters, int threadCount, DirectionRequests? download = null, DirectionRequests? upload = null)
    {
        var downloads = download?.BuildDetails() ?? [];
        var uploads = upload?.BuildDetails() ?? [];
        var cancelled = ct.IsCancellationRequested;
        var downloadOk = downloads.Any(d => !d.IsFailed) || (cancelled && traffic.Downloaded > 0);
        var uploadOk = uploads.Any(d => !d.IsFailed);
        var (dl, ul) = traffic.AverageRates(elapsed);
        // 网卡同时记录双向流量，即使 HTTP 失败也可能有握手、错误页或其他应用的流量。
        var result = new SpeedTestResult
        {
            WasCancelled = cancelled,
            Timestamp = DateTime.Now,
            DownloadMbps = downloadOk && traffic.HasCounterSample ? dl : null,
            UploadMbps = uploadOk && traffic.HasCounterSample ? ul : null,
            // 双向中只有一侧成功时，另一侧的错误页、握手等不能垫高峰值。
            PeakMbps = !traffic.HasCounterSample ? 0 : (downloadOk, uploadOk) switch
            {
                (true, true) => traffic.PeakRate,
                (true, false) => traffic.PeakDownload,
                (false, true) => traffic.PeakUpload,
                _ => 0
            },
            ErrorMessage = !downloadOk && !uploadOk ? "没有成功的测速请求" :
                !traffic.HasCounterSample ? "未获取有效网卡流量样本" : null,
            NodeName = profileName,
            NetworkAdapterName = string.Join(", ", adapters.Select(a => a.Name)),
            NetworkAdapterId = adapters.Count == 1 ? adapters[0].Id : null,
            BytesDownloaded = traffic.Downloaded,
            BytesUploaded = traffic.Sent,
            TotalBytes = traffic.TotalBytes,
            DurationSeconds = elapsed,
            ThreadCount = threadCount,
            UrlDetails = MergeFullUrlDetails(downloads, uploads)
        };
        // 工作线程与网卡监测都已退出，此时才能保留包括尾段流量在内的最终样本。
        if (cancelled) throw new MeasurementCancelledException([result], ct);
        return result;
    }

    /// <summary>
    /// 多 URL 并发下载测速
    /// </summary>
    /// <param name="urls">要测速的 URL 列表</param>
    /// <param name="threadCount">并发线程数 (2~1024)</param>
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

        ct.ThrowIfCancellationRequested();
        threadCount = Math.Clamp(threadCount, 2, 1024);

        var overall = Stopwatch.StartNew();
        var traffic = new TrafficState();

        // 内部取消令牌：方法返回时取消所有后台任务
        using var internalCts = new CancellationTokenSource();
        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Max(1, _options.TestTimeoutSec)));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, internalCts.Token, timeoutCts.Token);
        var ctLinked = linkedCts.Token;

        var adaptiveMaxBase = _options.AdaptiveThreadsEnabled
            ? (adaptiveThreadCap > 0 ? Math.Max(8, adaptiveThreadCap) : Math.Max(8, GetAutomaticAdaptiveMax()))
            : 0;
        var useAdaptive = adaptiveMaxBase > 0;
        var startThreads = useAdaptive ? Math.Clamp(_options.AdaptiveStartThreads, 1, adaptiveMaxBase) : 0;
        AdaptiveController? adaptive = useAdaptive
            ? new AdaptiveController(adaptiveMaxBase, startThreads, _options.TestTimeoutSec, onActiveThreadCount)
            : null;

        var http = CreateEgressClient(adapters, client, out _, out var ownsHttpClient);
        using var ownedClient = ownsHttpClient ? http : null;

        var nicMonitorTask = StartNicMonitor(overall, internalCts.Token, adapters, traffic,
            onDownloadProgress, onUploadProgress, onAdapterRates,
            onAverageDownload, onAverageUpload, onAverageTotal, onAverageSpeed,
            onTotalBytes, downloadAdaptive: adaptive, mode: TestMode.Download);

        var quality = StartQualityMonitoring(adapters, gateway, ctLinked, onLatency, onWanLatency, onJitter, onPacketLoss);

        var download = new DirectionRequests(TestMode.Download, urls, http, traffic, timeoutCts.Token, onUrlProgress);

        try
        {
            if (useAdaptive)
            {
                adaptive!.StartWorkers(ctLinked, download.RunAsync);
                await adaptive.WaitAsync();
            }
            else
            {
                await RunFixedWorkersAsync(threadCount, download, null, onActiveThreadCount, ctLinked);
            }
        }
        finally
        {
            overall.Stop();
            internalCts.Cancel();
            await Task.WhenAll(quality, nicMonitorTask);
        }
        return BuildResult(ct, traffic, overall.Elapsed.TotalSeconds, profileName, adapters,
            adaptive != null ? Math.Max(1, adaptive.Peak) : threadCount, download: download);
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
