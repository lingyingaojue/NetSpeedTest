using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using NetSpeedTest.Models;
using NetSpeedTest.Services.Net;

namespace NetSpeedTest.Services;

public partial class SpeedTestService
{
    private const string WanHost = "8.8.8.8";
    internal event Action<NetworkAdapterInfo, QualitySignal>? QualityStateChanged;

    internal static IPAddress? GetAdapterSourceIp(IReadOnlyList<NetworkAdapterInfo> adapters)
    {
        // 通配绑定或多张卡都不能证明样本属于某个源，不能退回默认路由。
        if (adapters is not { Count: 1 } || !IPAddress.TryParse(adapters[0].IPAddress, out var ip) ||
            !IsUnicastV4(ip) || IPAddress.IsLoopback(ip)) return null;
        var bytes = ip.GetAddressBytes();
        return bytes[0] == 169 && bytes[1] == 254 ? null : ip;
    }

    private static bool IsUnicastV4(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && address.GetAddressBytes()[0] is > 0 and < 224;

    private static string TargetOrDefault(string? target) => string.IsNullOrWhiteSpace(target) ? WanHost : target.Trim();

    private static async Task<IPAddress?> ResolveTargetAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host, out var ip)) return IsUnicastV4(ip) ? ip : null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(1000);
        var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, deadline.Token).ConfigureAwait(false);
        return addresses.FirstOrDefault(IsUnicastV4);
    }

    // 同一张网卡上，外网延迟与抖动经常指向同一地址；到期时间相同就共用一个 RTT。
    private sealed class Subscription(int interval, Action<double> publish, QualitySignal missing)
    {
        internal long Due;
        internal int Interval => interval;
        internal Action<double> Publish => publish;
        internal QualitySignal Missing => missing;
    }

    internal Task StartQualityMonitoring(IReadOnlyList<NetworkAdapterInfo> adapters, string? gateway,
        CancellationToken ct, Action<double>? onLatency, Action<double>? onWanLatency, Action<double>? onJitter,
        Action<PacketLossSample>? onPacketLoss)
    {
        if (ct.IsCancellationRequested || (onLatency == null && onWanLatency == null && onJitter == null && onPacketLoss == null)
            || GetAdapterSourceIp(adapters) is not { } source) return Task.CompletedTask;

        var adapter = adapters[0];
        void Signal(QualitySignal signal)
        {
            if (ct.IsCancellationRequested) return;
            try { QualityStateChanged?.Invoke(adapter, signal); }
            catch (Exception ex) { Logger.Log($"Quality state: {ex.Message}"); }
        }
        Signal(QualitySignal.Started);
        var latencyInterval = Math.Clamp(_options.LatencyPollIntervalMs,
            SpeedOptionLimits.LatencyPollIntervalMsMin, SpeedOptionLimits.LatencyPollIntervalMsMax);
        var jitterInterval = Math.Clamp(_options.JitterPollIntervalMs,
            SpeedOptionLimits.JitterPollIntervalMsMin, SpeedOptionLimits.JitterPollIntervalMsMax);
        var lossInterval = Math.Clamp(_options.PacketLossPollIntervalMs,
            SpeedOptionLimits.PacketLossPollIntervalMsMin, SpeedOptionLimits.PacketLossPollIntervalMsMax);
        var targets = new List<(string Host, Subscription Metric)>();
        if (onLatency != null && IPAddress.TryParse(adapter.Gateway ?? gateway, out var lan) && IsUnicastV4(lan) && !IPAddress.IsLoopback(lan))
            targets.Add((lan.ToString(), new(latencyInterval, onLatency, QualitySignal.LanUnavailable)));
        if (onWanLatency != null) targets.Add((WanHost, new(latencyInterval, onWanLatency, QualitySignal.WanUnavailable)));
        if (onJitter != null) targets.Add((TargetOrDefault(_options.JitterTargetHost), new(jitterInterval, onJitter, QualitySignal.JitterUnavailable)));

        var tasks = new List<Task>();
        foreach (var group in targets.GroupBy(x => x.Host, StringComparer.OrdinalIgnoreCase))
        {
            var metrics = group.Select(x => x.Metric).ToArray();
            LatencyMonitor? monitor = null;
            tasks.Add(PollTargetAsync(group.Key, metrics.Min(m => m.Interval), async (ip, elapsed) =>
            {
                monitor ??= new LatencyMonitor(source, ip);
                await monitor.SampleAsync(value =>
                {
                    foreach (var metric in metrics)
                        if (metric.Due <= elapsed && !ct.IsCancellationRequested) metric.Publish(value);
                }, () =>
                {
                    foreach (var metric in metrics) Signal(metric.Missing);
                }, ct, QualityProbe).ConfigureAwait(false);
                foreach (var metric in metrics)
                    if (metric.Due <= elapsed) metric.Due = NextDue(elapsed, metric.Interval);
                return metrics.Min(m => m.Due);
            }, ct));
        }
        if (onPacketLoss != null)
        {
            var host = TargetOrDefault(_options.PacketLossTargetHost);
            PacketLossMonitor? loss = null;
            tasks.Add(PollTargetAsync(host, lossInterval, async (ip, elapsed) =>
            {
                loss ??= new PacketLossMonitor(source, ip, host, onPacketLoss);
                await loss.RunBatchAsync(ct, QualityProbe).ConfigureAwait(false);
                return NextDue(elapsed, lossInterval);
            }, ct));
        }
        return Task.WhenAll(tasks);
    }

    internal Func<IPAddress, IPAddress, ProbeMethod, CancellationToken, Task<ProbeResult>> QualityProbe { get; init; }
        = QualityProbeTransport.ProbeAsync;

    internal static long NextDue(long elapsedMs, int periodMs) => (elapsedMs / periodMs + 1) * periodMs;

    // 按开测时钟调度而不是「探测耗时 + 轮询间隔」。慢周期合并过期刻度，不并发补发。
    internal static Task PollTargetAsync(string host, int retryMs, Func<IPAddress, long, Task<long>> sample,
        CancellationToken ct, Func<string, CancellationToken, Task<IPAddress?>>? resolve = null) => Task.Run(async () =>
    {
        var clock = Stopwatch.StartNew();
        IPAddress? address = null;
        resolve ??= ResolveTargetAsync;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                long due;
                try
                {
                    address ??= await resolve(host, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    var elapsed = clock.ElapsedMilliseconds;
                    due = address == null ? NextDue(elapsed, retryMs) : await sample(address, elapsed).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    Logger.Log($"Quality monitor ({host}): {ex.Message}");
                    due = NextDue(clock.ElapsedMilliseconds, retryMs);
                }
                // 系统计时器可能略早唤醒，不能因此额外启动整批丢包探测。
                long wait;
                while ((wait = due - clock.ElapsedMilliseconds) > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(wait), ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    });
}
