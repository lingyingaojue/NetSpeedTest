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
    internal sealed class TrafficState
    {
        // HTTP 有效载荷由 worker 逐块累加；网卡收发包含协议开销，只由监测任务更新。
        private long _downloaded;
        public long Downloaded => Interlocked.Read(ref _downloaded);
        public void RecordDownload(int count) => Interlocked.Add(ref _downloaded, count);
        private int _uploadAccepted;
        public void RecordAcceptedUpload() => Volatile.Write(ref _uploadAccepted, 1);
        public bool HasAcceptedUpload => Volatile.Read(ref _uploadAccepted) != 0;
        public long Received, Sent;
        public long TotalBytes => Received + Sent;
        public bool HasCounterSample { get; set; }
        public double? AverageStart { get; private set; }
        private long _warmupReceived, _warmupSent;
        public bool IsCompensating { get; private set; }
        public double PeakRate { get; private set; }
        public double PeakDownload { get; private set; }
        public double PeakUpload { get; private set; }
        private double _referenceRate, _belowThresholdSec;

        public void StartAverage(double elapsed)
        {
            AverageStart = elapsed;
            _warmupReceived = Received;
            _warmupSent = Sent;
        }

        public (double Download, double Upload) AverageRates(double elapsed)
        {
            // 掉速补偿只影响并发控制。不能保留掉速期间的流量，却从分母中扣除这段时间。
            if (AverageStart is not double start || elapsed <= start)
                return (Mbps(Received, elapsed), Mbps(Sent, elapsed));
            return (Mbps(Received - _warmupReceived, elapsed - start), Mbps(Sent - _warmupSent, elapsed - start));
        }

        public void ObserveRate(TestMode mode, double download, double upload, double interval, SpeedTestOptions options)
        {
            var rate = ModeRate(mode, download, upload);
            PeakDownload = Math.Max(PeakDownload, download);
            PeakUpload = Math.Max(PeakUpload, upload);
            PeakRate = Math.Max(PeakRate, rate);
            _referenceRate = Math.Max(_referenceRate, rate);
            if (!options.CompensationEnabled || !AverageStart.HasValue) return;
            if (rate >= _referenceRate * options.CompensationThreshold)
            {
                // 恢复后重设控制器的参照值，不得覆盖整场测速已观测到的峰值。
                if (IsCompensating) _referenceRate = rate;
                IsCompensating = false;
                _belowThresholdSec = 0;
            }
            else if (!IsCompensating)
            {
                _belowThresholdSec += interval;
                IsCompensating = _belowThresholdSec >= options.CompensationConfirmSec;
            }
        }
    }

    internal static double ModeRate(TestMode mode, double download, double upload) => mode switch
    {
        TestMode.Download => download,
        TestMode.Upload => upload,
        _ => download + upload
    };

    private static double Mbps(double bytes, double seconds) => seconds > 0 ? bytes * 8.0 / (seconds * 1_000_000.0) : 0;

    internal sealed class RateWindow(double windowSeconds)
    {
        private readonly Queue<(double End, double Duration, long Received, long Sent)> _samples = new();

        public (double Download, double Upload) Add(double end, double interval, long received, long sent)
        {
            if (interval > 0) _samples.Enqueue((end, interval, received, sent));
            var cutoff = end - windowSeconds;
            while (_samples.TryPeek(out var oldest) && oldest.End <= cutoff) _samples.Dequeue();
            double seconds = 0, rx = 0, tx = 0;
            foreach (var sample in _samples)
            {
                // 轮询周期未必整除窗口；按相交时长折算边界样本，不能多算一整个周期。
                var overlap = Math.Min(sample.Duration, sample.End - cutoff);
                seconds += overlap;
                rx += sample.Received * (overlap / sample.Duration);
                tx += sample.Sent * (overlap / sample.Duration);
            }
            return (Mbps(rx, seconds), Mbps(tx, seconds));
        }
    }

    /// <summary>
    /// URL 负载均衡器：探索阶段 worker 轮转覆盖全部 URL；全部探测后切换到最优 URL；不健康 URL 自动避让。
    /// </summary>

    internal sealed class UrlBalancer
    {
        private sealed class UrlHealth(string url)
        {
            public string Url { get; } = url;
            public bool Attempted;
            public bool Assigned;
            public int Success;
            public int Fail;
            public int ConsecutiveFail;
            public int Timeouts;
            public double AvgMbps;
            public DateTime CooldownUntilUtc;
            public double Score => AvgMbps * 10 - (Fail * 10 + Timeouts * 100) + Success;
        }

        private readonly object _sync = new();
        private readonly UrlHealth[] _urls;
        private readonly Dictionary<string, UrlHealth> _health;
        private readonly Dictionary<int, int> _nextUrlIndex = new();
        private readonly bool _useFastestAfterProbe;
        private int _assignedCount;
        private int _attemptedCount;

        public UrlBalancer(IEnumerable<string> urls, bool useFastestAfterProbe)
        {
            _useFastestAfterProbe = useFastestAfterProbe;
            _urls = urls.Distinct(StringComparer.OrdinalIgnoreCase).Select(u => new UrlHealth(u)).ToArray();
            _health = _urls.ToDictionary(h => h.Url, StringComparer.OrdinalIgnoreCase);
        }

        public string GetUrlForWorker(int workerId)
        {
            lock (_sync)
            {
                if (_urls.Length == 0) return string.Empty;
                if (_urls.Length == 1) return _urls[0].Url;
                if (!_nextUrlIndex.TryGetValue(workerId, out var cursor))
                    cursor = Math.Abs(workerId % _urls.Length);
                _nextUrlIndex[workerId] = (cursor + 1) % _urls.Length;

                // 从当前游标环形查找，先让每个地址都分配到请求，不在锁内构造候选列表或排序。
                if (_useFastestAfterProbe && _assignedCount < _urls.Length)
                {
                    for (var offset = 0; offset < _urls.Length; offset++)
                    {
                        var candidate = _urls[(cursor + offset) % _urls.Length];
                        if (candidate.Assigned) continue;
                        candidate.Assigned = true;
                        _assignedCount++;
                        return candidate.Url;
                    }
                }

                // 分配不等于有结果。下载等全部探测结束才择优，上传始终优先轮转。
                var preferred = _urls[cursor];
                var now = DateTime.UtcNow;
                if ((!_useFastestAfterProbe || _attemptedCount < _urls.Length) && now >= preferred.CooldownUntilUtc)
                    return preferred.Url;

                UrlHealth? best = null;
                foreach (var candidate in _urls)
                {
                    if (now < candidate.CooldownUntilUtc) continue;
                    if (best == null || candidate.Score > best.Score) best = candidate;
                }
                return (best ?? preferred).Url;
            }
        }

        private void MarkAttempted(UrlHealth h)
        {
            if (h.Attempted) return;
            if (!h.Assigned) { h.Assigned = true; _assignedCount++; }
            h.Attempted = true;
            _attemptedCount++;
        }

        public void ReportSuccess(string url, double avgMbps, double duration)
        {
            lock (_sync)
            {
                if (!_health.TryGetValue(url, out var h)) return;
                MarkAttempted(h);
                h.Success++;
                h.ConsecutiveFail = 0;
                h.Timeouts = 0;
                h.AvgMbps = h.AvgMbps <= 0 ? avgMbps : h.AvgMbps * 0.7 + avgMbps * 0.3;
                h.CooldownUntilUtc = DateTime.MinValue;
            }
        }

        public void ReportFailure(string url)
        {
            lock (_sync)
            {
                if (!_health.TryGetValue(url, out var h)) return;
                MarkAttempted(h);
                h.Fail++;
                h.ConsecutiveFail++;
                if (h.ConsecutiveFail >= 2) h.CooldownUntilUtc = DateTime.UtcNow.AddSeconds(10);
            }
        }

        public void ReportTimeout(string url)
        {
            lock (_sync)
            {
                if (!_health.TryGetValue(url, out var h)) return;
                MarkAttempted(h);
                h.Timeouts++;
                h.ConsecutiveFail++;
                h.CooldownUntilUtc = DateTime.UtcNow.AddSeconds(10);
            }
        }

        /// <summary>
        /// 本次测速的每个 URL 结果快照。
        /// 上传路径以字节计数器作为速率来源，本身没有逐 URL 速率，
        /// 但必须能看出哪些 URL 被服务器拒收或超时，否则状态会退化成“测速完成”。
        /// </summary>
        public List<UrlTestDetail> BuildDetails(bool attemptedOnly = false)
        {
            lock (_sync)
            {
                // 节点清单可包含全部地址，但成绩只统计已有明确结果的请求。
                return _urls.Where(h => !attemptedOnly || h.Attempted).Select(h =>
                {
                    var failed = h.Assigned && h.Success == 0 && (h.Fail > 0 || h.Timeouts > 0);
                    return new UrlTestDetail
                    {
                        Url = h.Url,
                        Host = GetHostFromUrl(h.Url),
                        AvgMbps = h.AvgMbps,
                        PeakMbps = 0,
                        BytesDownloaded = 0,
                        DurationSeconds = 0,
                        IsFailed = failed,
                        ErrorMessage = failed
                            ? h.Timeouts > 0 && h.Fail == 0
                                ? $"Timeout x{h.Timeouts}"
                                : $"Rejected/failed x{h.Fail + h.Timeouts}"
                            : null
                    };
                }).ToList();
            }
        }
    }

    /// <summary>
    /// 合并双向测速的下载/上传逐 URL 明细（BUG-BIDI-002 修复）。
    /// 跨方向不去重：同一 URL 在下载、上传是两个独立动作，各保留一条并靠 <see cref="UrlTestDetail.Direction"/> 区分；
    /// 各侧的成败/超时标记原样保留，使结果窗“成功/失败”计数等于两侧之和，而不是恒为 0。
    /// 入参为 <see cref="UrlBalancer.BuildDetails"/> 新建的快照，就地设置 Direction 不会回写均衡器内部状态。
    /// </summary>

    internal static List<UrlTestDetail> MergeFullUrlDetails(
        IEnumerable<UrlTestDetail> downloadDetails, IEnumerable<UrlTestDetail> uploadDetails)
    {
        var merged = new List<UrlTestDetail>();
        foreach (var d in downloadDetails) { d.Direction = TestMode.Download.ToDirection(); merged.Add(d); }
        foreach (var u in uploadDetails) { u.Direction = TestMode.Upload.ToDirection(); merged.Add(u); }
        return merged;
    }

    private Task StartNicMonitor(Stopwatch overall, CancellationToken stop, List<NetworkAdapterInfo> adapters, TrafficState st,
        Action<double, double, long>? download, Action<double, double, long>? upload, Action<string, double, double>? adapterRates,
        Action<double>? averageDownload, Action<double>? averageUpload, Action<double>? averageTotal, Action<double>? averageSpeed,
        Action<long>? totalBytes, AdaptiveController? downloadAdaptive = null, AdaptiveController? uploadAdaptive = null,
        TestMode mode = TestMode.Full)
    {
        // 必须在启动 worker 之前取基线，否则首个轮询间隔内的流量将永久丢失。
        var previous = new Dictionary<string, (long Received, long Sent)>();
        foreach (var adapter in adapters)
            if (_networkInfo.GetCurrentBytes(adapter.Id) is { } initial) previous[adapter.Id] = initial;
        if (_options.AverageDelaySec <= 0) st.StartAverage(0);

        return Task.Run(async () =>
        {
            try
            {
                double lastTime = 0;
                var window = new RateWindow(_options.RateWindowSec);
                // 方向级启动预热：某方向尚未产生流量前不让对应控制器观察，
                // 避免首个 0 样本把 _bestRate 锁死或把后续起量误判为掉速。
                var downloadAdaptiveSeen = false;
                var uploadAdaptiveSeen = false;
                while (true)
                {
                    // 只在所有 worker 退出后停止；取消和超时也必须交付最后一个不完整的周期。
                    var wait = _options.NicPollIntervalMs;
                    if (!st.AverageStart.HasValue)
                        wait = Math.Min(wait, Math.Max(1, (int)Math.Ceiling((_options.AverageDelaySec - overall.Elapsed.TotalSeconds) * 1000)));
                    try { await Task.Delay(wait, stop); }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                    var final = stop.IsCancellationRequested;
                    var e = overall.Elapsed.TotalSeconds;
                    var interval = e - lastTime;
                    // 同一底层线路可能同时出现在物理和虚拟网卡上。未经有效下载或服务端
                    // 确认的上传不能贡献速率，否则握手、错误页和后台流量会抬高合计曲线。
                    var downloaded = st.Downloaded;
                    var hasDownload = downloaded > 0;
                    var hasUpload = st.HasAcceptedUpload;
                    long received = 0, sent = 0;
                    foreach (var adapter in adapters)
                    {
                        if (_networkInfo.GetCurrentBytes(adapter.Id) is not { } current) continue;
                        if (previous.TryGetValue(adapter.Id, out var prior))
                        {
                            st.HasCounterSample = true;
                            // 网卡重置后从新基线继续，不能回退累计量或把历史计数当作本次流量。
                            var rx = Math.Max(0, current.Received - prior.Received);
                            var tx = Math.Max(0, current.Sent - prior.Sent);
                            received += rx;
                            sent += tx;
                            adapterRates?.Invoke(adapter.Name,
                                hasDownload ? Mbps(rx, interval) : 0, hasUpload ? Mbps(tx, interval) : 0);
                        }
                        previous[adapter.Id] = current;
                    }
                    st.Received += received;
                    st.Sent += sent;
                    if (!final && !st.AverageStart.HasValue && e >= _options.AverageDelaySec) st.StartAverage(e);

                    var (downloadRate, uploadRate) = window.Add(e, interval,
                        hasDownload ? received : 0, hasUpload ? sent : 0);
                    totalBytes?.Invoke(st.TotalBytes);
                    download?.Invoke(e, downloadRate, downloaded);
                    upload?.Invoke(e, uploadRate, st.Sent);
                    if (st.HasCounterSample && (final || st.AverageStart is double start && e > start))
                    {
                        var (dl, ul) = st.AverageRates(e);
                        if (!hasDownload) dl = 0;
                        if (!hasUpload) ul = 0;
                        if (mode != TestMode.Upload) averageDownload?.Invoke(dl);
                        if (mode != TestMode.Download) averageUpload?.Invoke(ul);
                        var average = ModeRate(mode, dl, ul);
                        averageTotal?.Invoke(average);
                        averageSpeed?.Invoke(average);
                    }
                    st.ObserveRate(mode, downloadRate, uploadRate, interval, _options);
                    if (final) break;
                    downloadAdaptiveSeen |= downloadRate > 0;
                    uploadAdaptiveSeen |= uploadRate > 0;
                    if (downloadAdaptiveSeen) downloadAdaptive?.Observe(downloadRate, st.IsCompensating, e);
                    if (uploadAdaptiveSeen) uploadAdaptive?.Observe(uploadRate, st.IsCompensating, e);
                    lastTime = e;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Logger.Log($"NIC error: {ex.Message}"); }
        });
    }

    /// <summary>
    /// 双向模式的自适应反馈取下载/上传中较小的一侧（瓶颈方向），
    /// 避免下载吞吐远高于上传时，上传方向的加压增益被合计值稀释而提前停止。
    /// </summary>

    internal static double SelectAdaptiveObserveValue(int throughputMode, double downloadMbps, double uploadMbps)
        => throughputMode == 1 ? downloadMbps
         : throughputMode == 2 ? uploadMbps
         : Math.Min(downloadMbps, uploadMbps);

    /// <summary>
    /// 双向模式启动预热门控：下载、上传都产生过流量后才开始观察。
    /// 否则先起量的单方向速率会先写入 _bestRate，另一方向稍后起量时会被误判为掉速，
    /// 导致 target 被错误回缩、上传并发无法爬升。
    /// </summary>

    internal static bool ShouldObserveAdaptiveValue(int throughputMode, bool downloadSeen, bool uploadSeen)
        => throughputMode != 0 || (downloadSeen && uploadSeen);

    /// <summary>
    /// 双向自适应模式下把起始线程数拆到下载/上传两个独立控制器，各自至少 1 个。
    /// </summary>

    private bool HasMultipleActiveAdapters()
    {
        try
        {
            return _networkInfo.GetAdapters(includeVirtual: true).Count > 1;
        }
        catch (Exception ex)
        {
            Logger.Log($"[NIC] 活动网卡枚举失败，按多网卡环境处理: {ex.Message}");
            return true;
        }
    }
    /// <summary>
    /// 为指定网卡创建绑定源 IP 的 HttpClient（ConnectCallback 内 Socket.Bind 绑定源 IP）
    /// 创建失败返回 null（该网卡将被跳过）
    /// </summary>

    private HttpClient? CreateNicBoundClient(NetworkAdapterInfo adapter)
    {
        try
        {
            if (string.IsNullOrEmpty(adapter.IPAddress)) return null;
            if (!IPAddress.TryParse(adapter.IPAddress, out var localIp)) return null;
            if (localIp.AddressFamily != AddressFamily.InterNetwork) return null;
            var addressBytes = localIp.GetAddressBytes();
            if (localIp.Equals(IPAddress.Any) || IPAddress.IsLoopback(localIp)) return null;
            if (addressBytes.Length == 4 && addressBytes[0] == 169 && addressBytes[1] == 254) return null;
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                // F-05：禁止自动跟随重定向，逐跳改用经校验的跟随逻辑。
                AllowAutoRedirect = false,
                SslOptions = new System.Net.Security.SslClientAuthenticationOptions
                {
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13
                },
                ConnectCallback = async (ctx, ct) =>
                {
                    var port = ctx.DnsEndPoint.Port;
                    // 绑定的是 IPv4 socket，只取 IPv4 候选；同一 Host 做简单缓存，避免重复 DNS 解析
                    var host = ctx.DnsEndPoint.Host;
                    if (!_dnsCache.TryGetValue(host, out var addrs))
                    {
                        addrs = await Dns.GetHostAddressesAsync(host, ct);
                        _dnsCache[host] = addrs;
                    }
                    var candidates = addrs.Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToList();
                    if (candidates.Count == 0) throw new SocketException((int)SocketError.HostNotFound);

                    Exception? last = null;
                    foreach (var ip in candidates)
                    {
                        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                        try
                        {
                            socket.Bind(new IPEndPoint(localIp, 0));
                            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            cts.CancelAfter(TimeSpan.FromSeconds(5));
                            await socket.ConnectAsync(new IPEndPoint(ip, port), cts.Token);
                            return new NetworkStream(socket, ownsSocket: true);
                        }
                        catch (Exception ex)
                        {
                            last = ex;
                            socket.Dispose();
                        }
                    }
                    throw last ?? new SocketException((int)SocketError.HostNotFound);
                }
            };
            var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(900) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(NetSpeedTest.Helpers.AppVersion.UserAgent);
            return client;
        }
        catch (Exception ex)
        {
            Logger.Log($"NIC 绑定失败 ({adapter.Name}): {ex.Message}");
            return null;
        }
    }


    /// <summary>
    /// 多网卡同时测速：每张网卡独立绑定 HttpClient 并行测速，返回每张网卡各自结果。
    /// </summary>
}
