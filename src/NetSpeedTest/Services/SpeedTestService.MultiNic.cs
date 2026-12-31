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
    internal static async Task<List<SpeedTestResult>> ScheduleNicTestsAsync(
        int count, int threadCount, int adaptiveMax,
        Func<int, int, int, Task<SpeedTestResult>> runNic, CancellationToken ct,
        Func<int, CancellationToken, Task>? delay = null)
    {
        // 底层固定模式每卡至少 2 线程；自适应使用独立的每方向预算，每卡至少 8。
        const int adaptiveMin = 8;
        if (count == 0) return [];
        var threads = Math.Clamp(threadCount, SpeedOptionLimits.ThreadCountMin, SpeedOptionLimits.ThreadCountMax);
        var slots = Math.Min(count, adaptiveMax > 0
            ? Math.Max(1, adaptiveMax / adaptiveMin)
            : threads / SpeedOptionLimits.ThreadCountMin);
        var results = new SpeedTestResult?[count];
        var next = slots - 1;
        delay ??= Task.Delay;

        // 余数分给前几个槽位，而非网卡序号；下一张卡继承空闲槽位的预算，乱序完成也不会超额。
        int Share(int budget, int slot) => budget / slots + (slot < budget % slots ? 1 : 0);
        async Task RunSlotAsync(int slot)
        {
            var perNicThreads = Math.Max(SpeedOptionLimits.ThreadCountMin, Share(threads, slot));
            var adaptiveCap = adaptiveMax > 0 ? Math.Max(adaptiveMin, Share(adaptiveMax, slot)) : 0;
            ct.ThrowIfCancellationRequested();
            if (adaptiveCap > 0 && slot > 0)
                await delay(300 * slot, ct).ConfigureAwait(false);

            for (var index = slot; index < count; index = Interlocked.Increment(ref next))
            {
                ct.ThrowIfCancellationRequested();
                try { results[index] = await runNic(index, perNicThreads, adaptiveCap).ConfigureAwait(false); }
                catch (MeasurementCancelledException ex) when (ct.IsCancellationRequested)
                {
                    results[index] = ex.Results.Single();
                    return;
                }
            }
        }

        // 取消排队/错峰中的网卡也要等已启动的测速收尾，再由调用者释放绑定客户端。
        try { await Task.WhenAll(Enumerable.Range(0, slots).Select(RunSlotAsync)).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        // 未开测的槽位只记录取消，不填入零速率或虚构已用线程。
        if (ct.IsCancellationRequested)
            throw new MeasurementCancelledException(results.Select(r => r ?? new() { WasCancelled = true }).ToList(), ct);
        return results.Select(r => r!).ToList();
    }

    internal sealed class MultiNicProgress(int count, Action<double, double, long>? download,
        Action<double, double, long>? upload, Action<long>? total)
    {
        private readonly object _sync = new();
        private readonly double[] _dlRate = new double[count], _ulRate = new double[count];
        private readonly long[] _dlBytes = new long[count], _ulBytes = new long[count], _totalBytes = new long[count];

        // 各回调提供的是不同口径的累计值。更新、求和、发布按同一顺序串行，避免旧快照覆盖新值。
        public void Download(int i, double elapsed, double rate, long bytes)
        {
            lock (_sync)
            {
                _dlRate[i] = rate;
                _dlBytes[i] = bytes;
                download?.Invoke(elapsed, _dlRate.Sum(), _dlBytes.Sum());
            }
        }

        public void Upload(int i, double elapsed, double rate, long bytes)
        {
            lock (_sync)
            {
                _ulRate[i] = rate;
                _ulBytes[i] = bytes;
                upload?.Invoke(elapsed, _ulRate.Sum(), _ulBytes.Sum());
            }
        }

        public void Total(int i, long bytes)
        {
            lock (_sync)
            {
                _totalBytes[i] = bytes;
                total?.Invoke(_totalBytes.Sum());
            }
        }

        public void Finish(int i)
        {
            // 下一批网卡只继承已完成网卡的累计字节，不继承瞬时速率。
            lock (_sync) { _dlRate[i] = _ulRate[i] = 0; }
        }
    }

    internal static Action<PacketLossSample>? BindPacketLoss(NetworkAdapterInfo adapter,
        Action<PacketLossSample>? aggregate, MultiNicMetricCallbacks? metrics)
    {
        if (metrics?.OnPacketLoss is not { } perAdapter) return aggregate;
        return sample =>
        {
            aggregate?.Invoke(sample);
            perAdapter(adapter, sample);
        };
    }

    public async Task<List<SpeedTestResult>> RunMultiNicTestsAsync(
        List<string> dlUrls, List<string> ulUrls, int threadCount,
        List<NetworkAdapterInfo> adapters, string profileName, string? gateway = null,
        Action<NetworkAdapterInfo, double, double, long>? onNicDownloadProgress = null,
        Action<NetworkAdapterInfo, double, double, long>? onNicUploadProgress = null,
        Action<NetworkAdapterInfo, double, double>? onNicAdapterRates = null,
        Action<double, double, long>? onDownloadProgress = null,
        Action<double, double, long>? onUploadProgress = null,
        Action<string, double, double>? onAdapterRates = null,
        Action<int>? onActiveThreadCount = null,
        Action<double>? onLatency = null, Action<double>? onWanLatency = null, Action<double>? onJitter = null,
        Action<double>? onAverageSpeed = null, Action<double>? onAverageDownload = null,
        Action<double>? onAverageUpload = null, Action<double>? onAverageTotal = null,
        Action<long>? onTotalBytes = null,
        Action<PacketLossSample>? onPacketLoss = null,
        CancellationToken ct = default,
        List<NetworkAdapterInfo>? monitorAdapters = null,
        MultiNicMetricCallbacks? metricCallbacks = null)
    {
        bool hasDl = dlUrls.Count > 0, hasUl = ulUrls.Count > 0;
        if (!hasDl && !hasUl) throw new ArgumentException("无可用测速地址");
        if (adapters == null || adapters.Count == 0) throw new ArgumentException("至少需要一个活跃网卡");
        if (ct.IsCancellationRequested && adapters.Count > 1)
            throw new MeasurementCancelledException(adapters.Select(a => new SpeedTestResult
            {
                WasCancelled = true, NetworkAdapterId = a.Id, NetworkAdapterName = a.Name, NodeName = profileName
            }).ToList(), ct);
        ct.ThrowIfCancellationRequested();

        _dnsCache.Clear();
        // 单网卡分支：Run* 内部会在系统存在其他活动网卡时自动绑定选中网卡源 IP；
        // 仅当系统只有一张活动网卡时才走默认路由，以兼容单网卡环境。
        if (adapters.Count == 1)
        {
            var single = adapters[0];
            var nicOnly = new List<NetworkAdapterInfo> { single };
            var monitor = monitorAdapters is { Count: 1 } && monitorAdapters[0].Id == single.Id &&
                monitorAdapters[0].IPAddress == single.IPAddress ? monitorAdapters : nicOnly;
            var nicGw = single.Gateway;

            Action<double, double, long> singleDl = (e, r, b) =>
            {
                onNicDownloadProgress?.Invoke(single, e, r, b);
                onDownloadProgress?.Invoke(e, r, b);
            };
            Action<double, double, long> singleUl = (e, r, b) =>
            {
                onNicUploadProgress?.Invoke(single, e, r, b);
                onUploadProgress?.Invoke(e, r, b);
            };
            Action<string, double, double> singleAr = (name, dl, ul) =>
            {
                onNicAdapterRates?.Invoke(single, dl, ul);
                onAdapterRates?.Invoke(name, dl, ul);
            };

            Action<double>? singleLatency = onLatency;
            Action<double>? singleWanLatency = onWanLatency;
            Action<double>? singleJitter = onJitter;
            if (metricCallbacks?.OnLatency != null) singleLatency = v => metricCallbacks.OnLatency(single, v);
            if (metricCallbacks?.OnWanLatency != null) singleWanLatency = v => metricCallbacks.OnWanLatency(single, v);
            if (metricCallbacks?.OnJitterRtt != null) singleJitter = v => metricCallbacks.OnJitterRtt(single, v);
            var singleLoss = BindPacketLoss(single, onPacketLoss, metricCallbacks);

            SpeedTestResult singleResult;
            if (hasDl && hasUl)
                singleResult = await RunFullTestAsync(dlUrls, ulUrls, threadCount, monitor, profileName, nicGw,
                    singleDl, singleUl, singleAr, onActiveThreadCount,
                    singleLatency, singleWanLatency, singleJitter,
                    onAverageDownload, onAverageUpload, onAverageTotal, onTotalBytes, singleLoss, 0, ct);
            else if (hasDl)
                singleResult = await RunMultiUrlTestAsync(dlUrls, threadCount, monitor, profileName, nicGw,
                    null, singleDl, singleUl, singleAr, onActiveThreadCount,
                    singleLatency, singleWanLatency, singleJitter,
                    onAverageSpeed, onAverageDownload, onAverageUpload, onAverageTotal, onTotalBytes, singleLoss, 0, ct);
            else
                singleResult = await RunUploadTestAsync(ulUrls, threadCount, monitor, profileName, nicGw,
                    singleDl, singleUl, singleAr, onActiveThreadCount,
                    singleLatency, singleWanLatency, singleJitter,
                    onAverageDownload, onAverageUpload, onAverageTotal, onTotalBytes, singleLoss, 0, ct);

            singleResult.NetworkAdapterId ??= single.Id;
            return new List<SpeedTestResult> { singleResult };
        }


        var nicClients = new List<(NetworkAdapterInfo adapter, HttpClient? client)>();
        var failedAdapters = new List<NetworkAdapterInfo>();
        foreach (var a in adapters)
        {
            if (string.IsNullOrEmpty(a.IPAddress))
            {
                failedAdapters.Add(a);
                continue;
            }
            var c = CreateNicBoundClient(a);
            if (c != null) nicClients.Add((a, c));
            else failedAdapters.Add(a);
        }

        try
        {
            if (nicClients.Count == 0)
            {
                return failedAdapters.Select(a => new SpeedTestResult
                {
                    Timestamp = DateTime.Now,
                    NodeName = profileName,
                    NetworkAdapterName = a.Name,
                    NetworkAdapterId = a.Id,
                    ErrorMessage = "无法创建绑定连接",
                    TestType = (hasDl && hasUl ? TestMode.Full : hasDl ? TestMode.Download : TestMode.Upload).ToTestType()
                }).ToList();
            }

            int n = nicClients.Count;
            var progress = new MultiNicProgress(n, onDownloadProgress, onUploadProgress, onTotalBytes);
            var aggLock = new object();
            var avgDl = new double[n]; var avgUl = new double[n]; var avgTot = new double[n]; var avgSpd = new double[n];
            var actCount = new int[n];

            Action<double, double, long> WrapDl(int i, NetworkAdapterInfo adapter) => (e, r, b) =>
            {
                onNicDownloadProgress?.Invoke(adapter, e, r, b);
                progress.Download(i, e, r, b);
            };
            Action<double, double, long> WrapUl(int i, NetworkAdapterInfo adapter) => (e, r, b) =>
            {
                onNicUploadProgress?.Invoke(adapter, e, r, b);
                progress.Upload(i, e, r, b);
            };
            Action<string, double, double> WrapAdapterRates(NetworkAdapterInfo adapter) => (name, dl, ul) =>
            {
                onNicAdapterRates?.Invoke(adapter, dl, ul);
                onAdapterRates?.Invoke(name, dl, ul);
            };
            Action<long> WrapBytes(int i) => b => progress.Total(i, b);
            Action<int> WrapAct(int i) => c => { lock (aggLock) { actCount[i] = c; onActiveThreadCount?.Invoke(actCount.Sum()); } };
            Action<double> WrapAvgDl(int i) => v => { lock (aggLock) { avgDl[i] = v; onAverageDownload?.Invoke(avgDl.Sum()); } };
            Action<double> WrapAvgUl(int i) => v => { lock (aggLock) { avgUl[i] = v; onAverageUpload?.Invoke(avgUl.Sum()); } };
            Action<double> WrapAvgTot(int i) => v => { lock (aggLock) { avgTot[i] = v; onAverageTotal?.Invoke(avgTot.Sum()); } };
            Action<double> WrapAvgSpd(int i) => v => { lock (aggLock) { avgSpd[i] = v; onAverageSpeed?.Invoke(avgSpd.Sum()); } };

            async Task<SpeedTestResult> RunNicAsync(int idx, int perNicThreads, int perNicAdaptiveCap)
            {
                var (adapter, client) = nicClients[idx];
                var nicOnly = new List<NetworkAdapterInfo> { adapter };
                // 传入的公共网关可能来自另一张卡；缺少自己的网关时只跳过内网探测。
                var nicGw = adapter.Gateway;
                Action<double>? nicLatency = metricCallbacks?.OnLatency == null ? onLatency : v => metricCallbacks!.OnLatency!(adapter, v);
                Action<double>? nicWanLatency = metricCallbacks?.OnWanLatency == null ? onWanLatency : v => metricCallbacks!.OnWanLatency!(adapter, v);
                Action<double>? nicJitter = metricCallbacks?.OnJitterRtt == null ? onJitter : v => metricCallbacks!.OnJitterRtt!(adapter, v);
                var nicPacketLoss = BindPacketLoss(adapter, onPacketLoss, metricCallbacks);

                try
                {
                    if (hasDl && hasUl)
                        return await RunFullTestAsync(dlUrls, ulUrls, perNicThreads, nicOnly, profileName, nicGw,
                            WrapDl(idx, adapter), WrapUl(idx, adapter), WrapAdapterRates(adapter), WrapAct(idx),
                            nicLatency, nicWanLatency, nicJitter, WrapAvgDl(idx), WrapAvgUl(idx), WrapAvgTot(idx), WrapBytes(idx), nicPacketLoss, perNicAdaptiveCap, ct, client);
                    if (hasDl)
                        return await RunMultiUrlTestAsync(dlUrls, perNicThreads, nicOnly, profileName, nicGw,
                            null, WrapDl(idx, adapter), WrapUl(idx, adapter), WrapAdapterRates(adapter), WrapAct(idx),
                            nicLatency, nicWanLatency, nicJitter, WrapAvgSpd(idx), WrapAvgDl(idx), WrapAvgUl(idx), WrapAvgTot(idx), WrapBytes(idx), nicPacketLoss, perNicAdaptiveCap, ct, client);
                    return await RunUploadTestAsync(ulUrls, perNicThreads, nicOnly, profileName, nicGw,
                        WrapDl(idx, adapter), WrapUl(idx, adapter), WrapAdapterRates(adapter), WrapAct(idx),
                        nicLatency, nicWanLatency, nicJitter, WrapAvgDl(idx), WrapAvgUl(idx), WrapAvgTot(idx), WrapBytes(idx), nicPacketLoss, perNicAdaptiveCap, ct, client);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    Logger.Log($"网卡 {adapter.Name} 测速失败: {ex.Message}");
                    return new SpeedTestResult
                    {
                        Timestamp = DateTime.Now,
                        NodeName = profileName,
                        NetworkAdapterName = adapter.Name,
                        ErrorMessage = ex.Message,
                        TestType = (hasDl && hasUl ? TestMode.Full : hasDl ? TestMode.Download : TestMode.Upload).ToTestType()
                    };
                }
                finally { progress.Finish(idx); }
            }

            List<SpeedTestResult> results;
            try
            {
                results = await ScheduleNicTestsAsync(n, threadCount,
                    _options.AdaptiveThreadsEnabled ? GetAutomaticAdaptiveMax() : 0, RunNicAsync, ct);
            }
            catch (MeasurementCancelledException ex) { results = ex.Results; }
            for (var i = 0; i < n; i++)
            {
                var row = results[i];
                row.NetworkAdapterId = nicClients[i].adapter.Id;
                row.NetworkAdapterName = nicClients[i].adapter.Name;
                row.NodeName = profileName;
            }
            foreach (var a in failedAdapters)
            {
                results.Add(new SpeedTestResult
                {
                    Timestamp = DateTime.Now,
                    NodeName = profileName,
                    NetworkAdapterName = a.Name,
                    NetworkAdapterId = a.Id,
                    ErrorMessage = "无法创建绑定连接",
                    TestType = (hasDl && hasUl ? TestMode.Full : hasDl ? TestMode.Download : TestMode.Upload).ToTestType()
                });
            }
            if (ct.IsCancellationRequested) throw new MeasurementCancelledException(results, ct);
            return results;
        }
        finally
        {
            foreach (var x in nicClients)
                if (x.client != null && !ReferenceEquals(x.client, _httpClient))
                    x.client.Dispose();
        }
    }
}
