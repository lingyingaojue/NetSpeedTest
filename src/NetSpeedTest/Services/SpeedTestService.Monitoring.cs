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
    internal static IPAddress? GetAdapterSourceIp(IReadOnlyList<NetworkAdapterInfo> adapters)
    {
        // 0.0.0.0 是通配绑定，不能据此把默认路由上的探测归到某张网卡。
        if (adapters is not { Count: 1 } || !IPAddress.TryParse(adapters[0].IPAddress, out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) return null;
        var bytes = ip.GetAddressBytes();
        return bytes[0] is 0 or >= 224 || (bytes[0] == 169 && bytes[1] == 254) ? null : ip;
    }

    /// <summary>
    /// UDP 探测单次发送的等待上限（毫秒）。
    /// </summary>

    private const int UdpProbeTimeoutMs = 1000;

    /// <summary>
    /// UDP 探测结果。用于区分“主机有响应”与“真的无响应”。
    /// </summary>

    internal enum UdpProbeOutcome
    {
        /// <summary>在超时前收到返回数据报。</summary>
        Response = 0,

        /// <summary>
        /// 收到 ICMP Port Unreachable 导致连接被重置。对已连接 UDP socket 而言这是
        /// 主机可达的确定性证据，必须计为成功，否则会误判为 100% 丢包 / 无延迟。
        /// </summary>
        PortUnreachable = 1,

        /// <summary>超时且没有任何响应。</summary>
        Timeout = 2
    }

    /// <summary>
    /// 判定已完成的 UDP 接收任务的探测结果（无网络依赖，供单测覆盖）。
    /// </summary>

    internal static UdpProbeOutcome ClassifyUdpProbeResult(Task receiveTask)
    {
        if (receiveTask == null || !receiveTask.IsCompleted) return UdpProbeOutcome.Timeout;

        if (receiveTask.IsCompletedSuccessfully) return UdpProbeOutcome.Response;

        if (receiveTask.IsFaulted && receiveTask.Exception != null)
        {
            foreach (var inner in receiveTask.Exception.Flatten().InnerExceptions)
            {
                if (inner is SocketException se && se.SocketErrorCode == SocketError.ConnectionReset)
                    return UdpProbeOutcome.PortUnreachable;
            }
        }

        return UdpProbeOutcome.Timeout;
    }

    /// <summary>
    /// 发送一次 UDP 探测并等待结果（数据报或 ICMP Port Unreachable），两者都算主机有响应。
    /// </summary>

    internal static async Task<UdpProbeOutcome> SendUdpProbeAsync(UdpClient udp, byte[] probe, int timeoutMs, CancellationToken ct)
    {
        await udp.SendAsync(probe, probe.Length);
        var receiveTask = udp.ReceiveAsync();
        using var probeCts = new CancellationTokenSource(timeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, probeCts.Token);
        var winner = await Task.WhenAny(receiveTask, Task.Delay(Timeout.Infinite, linkedCts.Token));
        if (winner != receiveTask)
        {
            // 超时：接收任务仍可能稍后因 ICMP 而失败，挂观察者避免未观察异常。
            _ = receiveTask.ContinueWith(static t => _ = t.Exception,
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return UdpProbeOutcome.Timeout;
        }

        // 关键：必须 await 以观察结果。ICMP Port Unreachable 会以 ConnectionReset 形式抛出。
        try
        {
            await receiveTask;
            return UdpProbeOutcome.Response;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
        {
            return UdpProbeOutcome.PortUnreachable;
        }
        catch (OperationCanceledException)
        {
            return UdpProbeOutcome.Timeout;
        }
    }

    /// <summary>
    /// 延迟测试：UDP → ICMP → TCP 443 → HTTPS HEAD → HTTP HEAD 五层回退
    /// </summary>

    private async Task<double> TestGatewayLatencyAsync(string host, CancellationToken ct, IPAddress? ip = null, IPAddress? sourceIp = null, HttpClient? probeClient = null)
    {
        var latencies = new List<double>();

        // 第一层：UDP 探测（端口 33434，主机回 ICMP Port Unreachable）
        try
        {
            var ipv4 = ip ?? (await Dns.GetHostAddressesAsync(host, ct)).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            if (ipv4 != null)
            {
                using var udp = sourceIp != null ? new UdpClient(new IPEndPoint(sourceIp, 0)) : new UdpClient();
                udp.Connect(ipv4, 33434);
                udp.Client.SendTimeout = 1000;
                udp.Client.ReceiveTimeout = 1000;
                var probe = new byte[] { 0x00 };
                for (int i = 0; i < 5; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var sw = Stopwatch.StartNew();
                        var outcome = await SendUdpProbeAsync(udp, probe, UdpProbeTimeoutMs, ct);
                        // 数据报与 ICMP Port Unreachable 都证明主机可达，均应计入延迟。
                        if (outcome != UdpProbeOutcome.Timeout)
                            latencies.Add(sw.Elapsed.TotalMilliseconds);
                    }
                    catch (OperationCanceledException) { }
                    catch { }
                    if (ct.IsCancellationRequested) break;
                    if (i < 4) try { await Task.Delay(50, ct); } catch { break; }
                }
            }
        }
        catch { }
        if (latencies.Count > 0) { Logger.Log($"延迟({host}): UDP={latencies.Average():F1}ms"); return latencies.Average(); }

        // 第二层：ICMP Ping
        if (sourceIp == null)
        {
        const int count = 10;
        using var ping = new Ping();
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(host, 1000);
                if (reply.Status == IPStatus.Success && reply.RoundtripTime > 0)
                    latencies.Add(reply.RoundtripTime);
            }
            catch { }
            if (i < count - 1)
                try { await Task.Delay(100, ct); } catch { break; }
        }
        if (latencies.Count > 0) { Logger.Log($"延迟({host}): ICMP={latencies.Average():F1}ms"); return latencies.Average(); }
        }

        // 第三层：TCP 连接 443
        for (int i = 0; i < 5; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var tcp = sourceIp != null ? new TcpClient(new IPEndPoint(sourceIp, 0)) : new TcpClient();
                var sw = Stopwatch.StartNew();
                await tcp.ConnectAsync(host, 443, ct);
                latencies.Add(sw.Elapsed.TotalMilliseconds);
            }
            catch { }
            if (i < 4)
                try { await Task.Delay(200, ct); } catch { break; }
        }
        if (latencies.Count > 0) { Logger.Log($"延迟({host}): TCP443={latencies.Average():F1}ms"); return latencies.Average(); }

        // 第四层：HTTPS HEAD
        for (int i = 0; i < 3; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, "https://" + host);
                var sw = Stopwatch.StartNew();
                using var resp = await (probeClient ?? _httpClient).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                latencies.Add(sw.Elapsed.TotalMilliseconds);
            }
            catch { }
            if (i < 2)
                try { await Task.Delay(300, ct); } catch { break; }
        }
        if (latencies.Count > 0) { Logger.Log($"延迟({host}): HTTPS_HEAD={latencies.Average():F1}ms"); return latencies.Average(); }

        // 第五层：HTTP HEAD（网关/路由器端口 80）
        for (int i = 0; i < 3; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, "http://" + host);
                var sw = Stopwatch.StartNew();
                using var resp = await (probeClient ?? _httpClient).SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                latencies.Add(sw.Elapsed.TotalMilliseconds);
            }
            catch { }
            if (i < 2)
                try { await Task.Delay(300, ct); } catch { break; }
        }
        var final = latencies.Count > 0 ? latencies.Average() : 0;
        Logger.Log(final > 0 ? $"延迟({host}): HTTP_HEAD={final:F1}ms" : $"延迟({host}): 四层全失败");
        return final;
    }

    /// <summary>
    /// 每张测速网卡各自启动并收尾有订阅的质量监测任务。
    /// </summary>

    private (Task? gatewayTask, Task wanTask, Task jitterTask, Task lossTask) StartGatewayAndWanLatency(string? gateway, CancellationToken ctLinked, Action<double>? onLatency, Action<double>? onWanLatency, Action<double>? onJitter, Action<PacketLossSample>? onPacketLoss, IPAddress? sourceIp = null, HttpClient? probeClient = null)
    {
        // 仅需吞吐量的调用不必启动与测速目标无关的网络探测。
        if (onLatency == null && onWanLatency == null && onJitter == null && onPacketLoss == null)
            return (null, Task.CompletedTask, Task.CompletedTask, Task.CompletedTask);

        Task? gt = null;
        if (onLatency != null && !string.IsNullOrEmpty(gateway))
        {
            Logger.Log($"网关延迟测试启动: gateway={gateway}");
            gt = Task.Run(async () => { try { while (!ctLinked.IsCancellationRequested) { try { var v = await TestGatewayLatencyAsync(gateway, ctLinked, sourceIp: sourceIp, probeClient: probeClient); if (v > 0) onLatency?.Invoke(v); } catch { break; } try { await Task.Delay(_options.LatencyPollIntervalMs, ctLinked); } catch { break; } } } catch { } });
        }
        var wt = onWanLatency == null ? Task.CompletedTask : Task.Run(async () => { try { var wHost = "8.8.8.8"; while (!ctLinked.IsCancellationRequested) { try { var v = await TestGatewayLatencyAsync(wHost, ctLinked, sourceIp: sourceIp, probeClient: probeClient); if (v > 0) onWanLatency(v); } catch { } try { await Task.Delay(_options.LatencyPollIntervalMs, ctLinked); } catch { break; } } } catch { } });
        var jt = onJitter == null ? Task.CompletedTask : Task.Run(async () => { try { try { await Task.Delay(TimeSpan.FromSeconds(_options.AverageDelaySec), ctLinked); } catch { return; } var jHost = string.IsNullOrEmpty(_options.JitterTargetHost) ? "8.8.8.8" : _options.JitterTargetHost; var jInterval = Math.Max(500, _options.JitterPollIntervalMs); while (!ctLinked.IsCancellationRequested) { try { var v = await TestGatewayLatencyAsync(jHost, ctLinked, sourceIp: sourceIp, probeClient: probeClient); if (v > 0) onJitter(v); } catch { } try { await Task.Delay(jInterval, ctLinked); } catch { break; } } } catch { } });
        // Ping 不支持指定源地址；没有可绑定的 IPv4 时宁可缺测，也不采集默认路由的丢包。
        var lossTask = onPacketLoss == null || sourceIp == null ? Task.CompletedTask
            : StartPacketLossMonitor(_options.PacketLossTargetHost, sourceIp, ctLinked, onPacketLoss);
        return (gt, wt, jt, lossTask);
    }

    // ====== 丢包率监测 ======

    private Task StartPacketLossMonitor(string host, IPAddress sourceIp, CancellationToken ct, Action<PacketLossSample> onPacketLoss)
    {
        return Task.Run(async () =>
        {
            try
            {
                var target = string.IsNullOrWhiteSpace(host) ? "8.8.8.8" : host;
                var ip = IPAddress.TryParse(target, out var address) ? address
                    : (await Dns.GetHostAddressesAsync(target, AddressFamily.InterNetwork, ct)).FirstOrDefault();
                if (ip?.AddressFamily != AddressFamily.InterNetwork) return;
                var interval = Math.Clamp(_options.PacketLossPollIntervalMs,
                    SpeedOptionLimits.PacketLossPollIntervalMsMin, SpeedOptionLimits.PacketLossPollIntervalMsMax);
                var monitor = new PacketLossMonitor(sourceIp, ip, target, onPacketLoss);

                while (!ct.IsCancellationRequested)
                {
                    await monitor.RunBatchAsync(ct);
                    await Task.Delay(interval, ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Logger.Log($"Packet loss monitor error: {ex.Message}"); }
        });
    }

    internal sealed class PacketLossMonitor(IPAddress sourceIp, IPAddress targetIp, string target, Action<PacketLossSample> publish)
    {
        // 按本次测试的源、目标独立确认 UDP 可测性，不能沿用另一张卡的成功记录。
        private bool _hasReply;

        private static async Task<UdpProbeOutcome> ProbeAsync(IPAddress source, IPAddress destination, CancellationToken ct)
        {
            using var udp = new UdpClient(new IPEndPoint(source, 0));
            udp.Connect(destination, 33434);
            return await SendUdpProbeAsync(udp, new byte[] { 0 }, UdpProbeTimeoutMs, ct);
        }

        internal async Task RunBatchAsync(CancellationToken ct,
            Func<IPAddress, IPAddress, CancellationToken, Task<UdpProbeOutcome>>? probe = null,
            Func<int, CancellationToken, Task>? delay = null)
        {
            const int batchSize = 5;
            probe ??= ProbeAsync;
            delay ??= Task.Delay;
            int sent = 0, received = 0;
            for (var i = 0; i < batchSize; i++)
            {
                if (i > 0) await delay(50, ct);
                ct.ThrowIfCancellationRequested();
                try
                {
                    var outcome = await probe(sourceIp, targetIp, ct);
                    sent++;
                    if (outcome is UdpProbeOutcome.Response or UdpProbeOutcome.PortUnreachable) received++;
                }
                catch (SocketException)
                {
                    // 本地绑定、连接或发送失败不等于网络丢包，不进入分母。
                }
            }

            // 接收与取消相撞时 SendUdpProbeAsync 也可能返回 Timeout，整批必须丢弃。
            ct.ThrowIfCancellationRequested();
            if (sent == 0 || (!_hasReply && received == 0)) return;
            _hasReply = true;
            publish(new PacketLossSample { Sent = sent, Received = received, Target = target, Method = "UDP" });
        }
    }
}
