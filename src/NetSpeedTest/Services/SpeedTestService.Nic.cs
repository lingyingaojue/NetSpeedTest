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
    private sealed class NicState {
        public long FR, FS, AR, AS, BR, BS;
        public bool R;
        public volatile bool IsCompensating;
        public double PeakRate, BelowThresholdSec, DropStartTime;
        public long DropStartBytes;
        public double TotalDropDuration;
        public long TotalDropBytes;
    }

    /// <summary>
    /// URL 负载均衡器：探索阶段 worker 轮转覆盖全部 URL；全部探测后切换到最优 URL；不健康 URL 自动避让。
    /// </summary>

    internal sealed class UrlBalancer
    {
        private sealed class UrlHealth
        {
            public bool Attempted;
            public bool Assigned;
            public int Success;
            public int Fail;
            public int ConsecutiveFail;
            public int Timeouts;
            public double AvgMbps;
            public DateTime CooldownUntilUtc;
        }

        private readonly object _sync = new();
        private readonly List<string> _urls;
        private readonly Dictionary<string, UrlHealth> _health = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, int> _nextUrlIndex = new();
        private readonly bool _useFastestAfterProbe;

        public UrlBalancer(IEnumerable<string> urls, bool useFastestAfterProbe)
        {
            _useFastestAfterProbe = useFastestAfterProbe;
            _urls = urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var u in _urls) _health[u] = new UrlHealth();
        }

        public string GetUrlForWorker(int workerId)
        {
            lock (_sync)
            {
                if (_urls.Count == 0) return string.Empty;
                if (!_nextUrlIndex.TryGetValue(workerId, out var cursor))
                    cursor = Math.Abs(workerId) % _urls.Count;

                // 探索阶段：每个 URL 至少被测一次后再进入“选择最快节点”阶段。
                var allAttempted = _useFastestAfterProbe && _urls.All(u => _health[u].Attempted);
                if (_useFastestAfterProbe && !allAttempted)
                {
                    var unvisited = _urls.Where(u => !_health[u].Assigned).ToList();
                    if (unvisited.Count > 0)
                    {
                        var nextUnvisited = unvisited
                            .OrderBy(u => (_urls.IndexOf(u) - cursor + _urls.Count) % _urls.Count)
                            .First();
                        _health[nextUnvisited].Assigned = true;
                        _nextUrlIndex[workerId] = (cursor + 1) % _urls.Count;
                        return nextUnvisited;
                    }
                }

                // 每个 worker 每次取完后前进到下一条 URL，避免 worker 数少于 URL 数时某些 URL 永远分不到线程。
                var preferred = _urls[cursor % _urls.Count];
                _nextUrlIndex[workerId] = (cursor + 1) % _urls.Count;
                if (!allAttempted && IsHealthy(preferred)) return preferred;

                var healthy = _urls.Where(IsHealthy).ToList();
                if (healthy.Count > 0)
                {
                    return healthy.OrderByDescending(u => Score(u)).First();
                }

                return preferred;
            }
        }

        public void ReportSuccess(string url, double avgMbps, double duration)
        {
            lock (_sync)
            {
                if (!_health.TryGetValue(url, out var h)) return;
                h.Assigned = true;
                h.Attempted = true;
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
                h.Assigned = true;
                h.Attempted = true;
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
                h.Assigned = true;
                h.Attempted = true;
                h.Timeouts++;
                h.ConsecutiveFail++;
                h.CooldownUntilUtc = DateTime.UtcNow.AddSeconds(10);
            }
        }

        private bool IsHealthy(string url)
        {
            if (!_health.TryGetValue(url, out var h)) return false;
            return DateTime.UtcNow >= h.CooldownUntilUtc;
        }

        private double Score(string url)
        {
            if (!_health.TryGetValue(url, out var h)) return -1;
            var failPenalty = h.Fail * 10 + h.Timeouts * 100;
            return h.AvgMbps * 10 - failPenalty + h.Success;
        }

        /// <summary>
        /// 本次测速的每个 URL 结果快照。
        /// 上传路径以字节计数器作为速率来源，本身没有逐 URL 速率，
        /// 但必须能看出哪些 URL 被服务器拒收或超时，否则状态会退化成“测速完成”。
        /// </summary>
        public List<UrlTestDetail> BuildDetails()
        {
            lock (_sync)
            {
                return _urls.Select(url =>
                {
                    var h = _health[url];
                    var failed = h.Assigned && h.Success == 0 && (h.Fail > 0 || h.Timeouts > 0);
                    return new UrlTestDetail
                    {
                        Url = url,
                        Host = GetHostFromUrl(url),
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

    private sealed class LongRef { public long Value; }

    /// <summary>
    /// 自适应并发控制器：动态调整实际并发线程数。
    /// </summary>
    /// <summary>
    /// 自适应并发控制器：粗扫 + 二分精调 + 稳态微调，硬上限严格受 MaxBase 约束。
    /// </summary>
    /// <summary>
    /// 分级动态线程池控制器。
    /// 容量阶梯：128 / 256 / 512 / 1024（多网卡时按份额折算）。
    /// 实际线程每次 +2，脉冲间隔 100~2000ms 动态调整。
    /// </summary>

    private Task StartNicMonitor(Stopwatch overall, CancellationToken c, List<NetworkAdapterInfo> ad, NicState st,
        Action<double, double, long>? dl, Action<double, double, long>? ul, Action<string, double, double>? ar,
        Action<double>? adl, Action<double>? aul, Action<double>? atl, Action<double>? as_, LongRef tbd,
        Action<long>? tb = null, int tc = 128, AdaptiveController? downloadAdaptive = null, AdaptiveController? uploadAdaptive = null, int initialDelayMs = 0)
    {
        var nicTask = Task.Run(async () =>
        {
            try
            {
                var lb = new Dictionary<string, (long R, long S)>(); double lt = 0; bool fp = true;
                var dh = new List<(double, double)>(); var uh = new List<(double, double)>();
                var ws = _options.RateWindowSec; bool as2 = false; long asb = 0; double ast = 0;
                var totalBytes = tbd;
                // 方向级启动预热：某方向尚未产生流量前不让对应控制器观察，
                // 避免首个 0 样本把 _bestRate 锁死或把后续起量误判为掉速。
                var downloadAdaptiveSeen = false;
                var uploadAdaptiveSeen = false;
                while (!c.IsCancellationRequested)
                {
                    try { await Task.Delay(initialDelayMs > 0 ? initialDelayMs : _options.NicPollIntervalMs, c); } catch { break; }
                    var e = overall.Elapsed.TotalSeconds; long dd = 0, du = 0;
                    foreach (var a in ad)
                    { var n = _networkInfo.GetCurrentBytes(a.Id); if (!n.HasValue) continue; if (lb.TryGetValue(a.Id, out var p)) { var x = n.Value.Received - p.R; var y = n.Value.Sent - p.S; if (x < 0 || y < 0) { lb[a.Id] = (n.Value.Received, n.Value.Sent); continue; } dd += x; du += y; var dt = e - lt; ar?.Invoke(a.Name, dt > 0 ? (x * 8.0) / (dt * 1_000_000.0) : 0, dt > 0 ? (y * 8.0) / (dt * 1_000_000.0) : 0); } lb[a.Id] = (n.Value.Received, n.Value.Sent); }
                    if (fp) { fp = false; st.FR = lb.Values.Sum(x => x.R); st.FS = lb.Values.Sum(x => x.S); }
                    else { st.AR = lb.Values.Sum(x => x.R); st.AS = lb.Values.Sum(x => x.S); }
                    if (!st.R && e >= _options.AverageDelaySec) { st.R = true; st.BR = lb.Values.Sum(x => x.R); st.BS = lb.Values.Sum(x => x.S); }
                    tb?.Invoke(Math.Max(0, st.AR + st.AS - st.FR - st.FS));
                    if (lt > 0) { var dt = e - lt; var dr = dt > 0 ? (dd * 8.0) / (dt * 1_000_000.0) : 0; var ur = dt > 0 ? (du * 8.0) / (dt * 1_000_000.0) : 0; dh.Add((e, dr)); dh.RemoveAll(x => e - x.Item1 > ws); uh.Add((e, ur)); uh.RemoveAll(x => e - x.Item1 > ws); dl?.Invoke(e, dh.Count > 0 ? dh.Average(x => x.Item2) : dr, Interlocked.Read(ref totalBytes.Value)); ul?.Invoke(e, uh.Count > 0 ? uh.Average(x => x.Item2) : ur, du); if (st.R) { var ae = e - _options.AverageDelaySec; adl?.Invoke(ae > 0 ? (st.AR - st.BR) * 8.0 / (ae * 1_000_000.0) : 0); aul?.Invoke(ae > 0 ? (st.AS - st.BS) * 8.0 / (ae * 1_000_000.0) : 0); atl?.Invoke(ae > 0 ? (st.AR - st.BR + st.AS - st.BS) * 8.0 / (ae * 1_000_000.0) : 0); } }
                    var sr = dh.Count > 0 ? dh.Average(x => x.Item2) : 0;
                    var ur_ = uh.Count > 0 ? uh.Average(x => x.Item2) : 0;
                    var combined = Math.Max(sr, ur_);
                    if (combined > st.PeakRate) st.PeakRate = combined;
                    if (_options.CompensationEnabled && st.R)
                    {
                        if (!st.IsCompensating && st.PeakRate > 0 && combined < st.PeakRate * _options.CompensationThreshold)
                        {
                            st.BelowThresholdSec += _options.NicPollIntervalMs / 1000.0;
                            if (st.BelowThresholdSec >= _options.CompensationConfirmSec)
                            {
                            st.IsCompensating = true;
                            st.BelowThresholdSec = 0;
                            st.DropStartTime = e;
                                st.DropStartBytes = st.AR + st.AS;
                            }
                        }
                        else if (st.IsCompensating && combined > st.PeakRate * 0.5)
                        {
                            st.IsCompensating = false;
                            st.PeakRate = combined;
                            st.TotalDropDuration += e - st.DropStartTime;
                            st.TotalDropBytes += Math.Max(0, st.AR + st.AS - st.DropStartBytes);
                        }
                        else if (!st.IsCompensating) { st.BelowThresholdSec = 0; }
                    }
                    if (downloadAdaptive != null)
                    {
                        if (downloadAdaptiveSeen || (downloadAdaptiveSeen = sr > 0))
                        {
                            downloadAdaptive.Observe(sr, st.IsCompensating, overall.Elapsed.TotalSeconds);
                        }
                    }
                    if (uploadAdaptive != null)
                    {
                        if (uploadAdaptiveSeen || (uploadAdaptiveSeen = ur_ > 0))
                        {
                            uploadAdaptive.Observe(ur_, st.IsCompensating, overall.Elapsed.TotalSeconds);
                        }
                    }
                    lt = e;
                    if (!as2 && e >= _options.AverageDelaySec) { as2 = true; asb = Interlocked.Read(ref totalBytes.Value); ast = e; }
                    if (as2 && as_ != null) { var b = Interlocked.Read(ref totalBytes.Value) - asb; var t_ = e - ast; as_(t_ > 0 ? (b * 8.0) / (t_ * 1_000_000.0) : 0); }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Logger.Log($"NIC error: {ex.Message}"); }
        });
        return nicTask;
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
