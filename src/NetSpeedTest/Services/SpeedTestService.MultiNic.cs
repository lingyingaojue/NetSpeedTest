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

        _dnsCache.Clear();
        // 单网卡分支：Run* 内部会在系统存在其他活动网卡时自动绑定选中网卡源 IP；
        // 仅当系统只有一张活动网卡时才走默认路由，以兼容单网卡环境。
        if (adapters.Count == 1)
        {
            var single = adapters[0];
            var nicOnly = new List<NetworkAdapterInfo> { single };
            var monitor = monitorAdapters ?? nicOnly;
            var nicGw = !string.IsNullOrEmpty(single.Gateway) ? single.Gateway : gateway;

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
        if (metricCallbacks?.OnLatency != null) singleLatency = v => metricCallbacks!.OnLatency!(single, v);
        if (metricCallbacks?.OnWanLatency != null) singleWanLatency = v => metricCallbacks!.OnWanLatency!(single, v);
        if (metricCallbacks?.OnJitterRtt != null) singleJitter = v => metricCallbacks!.OnJitterRtt!(single, v);

        SpeedTestResult singleResult;
            if (hasDl && hasUl)
                singleResult = await RunFullTestAsync(dlUrls, ulUrls, threadCount, monitor, profileName, nicGw,
                    singleDl, singleUl, singleAr, onActiveThreadCount,
                    singleLatency, singleWanLatency, singleJitter,
                    onAverageDownload, onAverageUpload, onAverageTotal, onTotalBytes, onPacketLoss, 0, ct);
            else if (hasDl)
                singleResult = await RunMultiUrlTestAsync(dlUrls, threadCount, monitor, profileName, nicGw,
                    null, singleDl, singleUl, singleAr, onActiveThreadCount,
                    singleLatency, singleWanLatency, singleJitter,
                    onAverageSpeed, onAverageDownload, onAverageUpload, onAverageTotal, onTotalBytes, onPacketLoss, 0, ct);
            else
                singleResult = await RunUploadTestAsync(ulUrls, threadCount, monitor, profileName, nicGw,
                    singleDl, singleUl, singleAr, onActiveThreadCount,
                    singleLatency, singleWanLatency, singleJitter,
                    onAverageDownload, onAverageUpload, onAverageTotal, onTotalBytes, onPacketLoss, 0, ct);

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

        using var lossCts = new CancellationTokenSource();
        var lossMonitor = onPacketLoss == null
            ? Task.CompletedTask
            : StartPacketLossMonitor(_options.PacketLossTargetHost, lossCts.Token, onPacketLoss);

        try
        {
            if (nicClients.Count == 0)
            {
                return failedAdapters.Select(a => new SpeedTestResult
                {
                    Timestamp = DateTime.Now,
                    NodeName = profileName,
                    NetworkAdapterName = a.Name,
                    ErrorMessage = "无法创建绑定连接",
                    TestType = (hasDl && hasUl ? TestMode.Full : hasDl ? TestMode.Download : TestMode.Upload).ToTestType()
                }).ToList();
            }

            int n = nicClients.Count;
            int perNicThreads = Math.Max(1, threadCount / n);
            var perNicAdaptiveCap = _options.AdaptiveThreadsEnabled ? Math.Max(1, GetAutomaticAdaptiveMax() / n) : 0;
            using var gate = new SemaphoreSlim(Math.Min(n, threadCount), Math.Min(n, threadCount));
            var aggLock = new object();
            var dlRate = new double[n]; var ulRate = new double[n]; var bytesVals = new long[n];
            var avgDl = new double[n]; var avgUl = new double[n]; var avgTot = new double[n]; var avgSpd = new double[n];
            var actCount = new int[n];

            Action<double, double, long> WrapDl(int i, NetworkAdapterInfo adapter) => (e, r, b) =>
            {
                lock (aggLock) { dlRate[i] = r; }
                onNicDownloadProgress?.Invoke(adapter, e, r, b);
                onDownloadProgress?.Invoke(e, dlRate.Sum(), bytesVals.Sum());
            };
            Action<double, double, long> WrapUl(int i, NetworkAdapterInfo adapter) => (e, r, b) =>
            {
                lock (aggLock) { ulRate[i] = r; }
                onNicUploadProgress?.Invoke(adapter, e, r, b);
                onUploadProgress?.Invoke(e, ulRate.Sum(), bytesVals.Sum());
            };
            Action<string, double, double> WrapAdapterRates(NetworkAdapterInfo adapter) => (name, dl, ul) =>
            {
                onNicAdapterRates?.Invoke(adapter, dl, ul);
                onAdapterRates?.Invoke(name, dl, ul);
            };
            Action<long> WrapBytes(int i) => b => { lock (aggLock) { bytesVals[i] = b; } onTotalBytes?.Invoke(bytesVals.Sum()); };
            Action<int> WrapAct(int i) => c => { lock (aggLock) { actCount[i] = c; } onActiveThreadCount?.Invoke(actCount.Sum()); };
            Action<double> WrapAvgDl(int i) => v => { lock (aggLock) { avgDl[i] = v; } onAverageDownload?.Invoke(avgDl.Sum()); };
            Action<double> WrapAvgUl(int i) => v => { lock (aggLock) { avgUl[i] = v; } onAverageUpload?.Invoke(avgUl.Sum()); };
            Action<double> WrapAvgTot(int i) => v => { lock (aggLock) { avgTot[i] = v; } onAverageTotal?.Invoke(avgTot.Sum()); };
            Action<double> WrapAvgSpd(int i) => v => { lock (aggLock) { avgSpd[i] = v; } onAverageSpeed?.Invoke(avgSpd.Sum()); };

            var tasks = new List<Task<SpeedTestResult>>();
            for (int i = 0; i < n; i++)
            {
                var idx = i;
                var adapter = nicClients[i].adapter;
                var client = nicClients[i].client;
                var nicOnly = new List<NetworkAdapterInfo> { adapter };
                var nicGw = !string.IsNullOrEmpty(adapter.Gateway) ? adapter.Gateway : gateway;
                Action<double>? nicLatency = metricCallbacks?.OnLatency == null ? onLatency : v => metricCallbacks!.OnLatency!(adapter, v);
                Action<double>? nicWanLatency = metricCallbacks?.OnWanLatency == null ? onWanLatency : v => metricCallbacks!.OnWanLatency!(adapter, v);
                Action<double>? nicJitter = metricCallbacks?.OnJitterRtt == null ? onJitter : v => metricCallbacks!.OnJitterRtt!(adapter, v);

                Task<SpeedTestResult> t;
                if (hasDl && hasUl)
                    t = RunFullTestAsync(dlUrls, ulUrls, perNicThreads, nicOnly, profileName, nicGw,
                        WrapDl(idx, adapter), WrapUl(idx, adapter), WrapAdapterRates(adapter), WrapAct(idx),
                        nicLatency, nicWanLatency, nicJitter, WrapAvgDl(idx), WrapAvgUl(idx), WrapAvgTot(idx), WrapBytes(idx), null, perNicAdaptiveCap, ct, client);
                else if (hasDl)
                    t = RunMultiUrlTestAsync(dlUrls, perNicThreads, nicOnly, profileName, nicGw,
                        null, WrapDl(idx, adapter), WrapUl(idx, adapter), WrapAdapterRates(adapter), WrapAct(idx),
                        nicLatency, nicWanLatency, nicJitter, WrapAvgSpd(idx), WrapAvgDl(idx), WrapAvgUl(idx), WrapAvgTot(idx), WrapBytes(idx), null, perNicAdaptiveCap, ct, client);
                else
                    t = RunUploadTestAsync(ulUrls, perNicThreads, nicOnly, profileName, nicGw,
                        WrapDl(idx, adapter), WrapUl(idx, adapter), WrapAdapterRates(adapter), WrapAct(idx),
                        nicLatency, nicWanLatency, nicJitter, WrapAvgDl(idx), WrapAvgUl(idx), WrapAvgTot(idx), WrapBytes(idx), null, perNicAdaptiveCap, ct, client);
                var task = t;
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(ct);
                    if (_options.AdaptiveThreadsEnabled && idx > 0) { try { await Task.Delay(300 * idx, ct); } catch (OperationCanceledException) { throw; } }
                    try { return await task; }
            catch (OperationCanceledException) { throw; }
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
                    finally { gate.Release(); }
                }));
            }

            var results = (await Task.WhenAll(tasks)).ToList();
            for (var i = 0; i < results.Count && i < nicClients.Count; i++)
                results[i].NetworkAdapterId = nicClients[i].adapter.Id;
            foreach (var a in failedAdapters)
            {
                results.Add(new SpeedTestResult
                {
                    Timestamp = DateTime.Now,
                    NodeName = profileName,
                    NetworkAdapterName = a.Name,
                    ErrorMessage = "无法创建绑定连接",
                    TestType = (hasDl && hasUl ? TestMode.Full : hasDl ? TestMode.Download : TestMode.Upload).ToTestType()
                });
            }
            return results;
        }
        finally
        {
            lossCts.Cancel();
            try { await lossMonitor; } catch { }

            foreach (var x in nicClients)
                if (x.client != null && !ReferenceEquals(x.client, _httpClient))
                    x.client.Dispose();
        }
    }
}
