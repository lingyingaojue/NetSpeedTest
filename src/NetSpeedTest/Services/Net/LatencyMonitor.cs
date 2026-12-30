using System.Net;

namespace NetSpeedTest.Services.Net;

internal enum ProbeMethod { Icmp, Udp, Tcp443, Tcp80 }
internal enum ProbeOutcome { LocalFailure, Reply, Timeout }
internal readonly record struct ProbeResult(ProbeOutcome Outcome, double RttMs = 0);
internal enum QualitySignal { Started, LanUnavailable, WanUnavailable, JitterUnavailable }

/// <summary>每个测速源和目标单独学习可用的协议。只发布一个协议的往返时间，不混合多个协议求平均。</summary>
internal sealed class LatencyMonitor(IPAddress source, IPAddress target)
{
    private static readonly ProbeMethod[] Methods = [ProbeMethod.Icmp, ProbeMethod.Udp, ProbeMethod.Tcp443, ProbeMethod.Tcp80];
    private ProbeMethod? _preferred;
    private int _misses;

    internal async Task SampleAsync(Action<double> publish, Action unavailable, CancellationToken ct,
        Func<IPAddress, IPAddress, ProbeMethod, CancellationToken, Task<ProbeResult>>? probe = null)
    {
        ct.ThrowIfCancellationRequested();
        probe ??= QualityProbeTransport.ProbeAsync;
        async Task<ProbeResult> TryAsync(ProbeMethod method, CancellationToken token)
        {
            try { return await probe(source, target, method, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return default; }
            catch (Exception ex)
            {
                Logger.Log($"Latency {method}: {ex.Message}");
                return default;
            }
        }

        bool Accept(ProbeMethod method, ProbeResult result)
        {
            ct.ThrowIfCancellationRequested();
            if (result.Outcome != ProbeOutcome.Reply || result.RttMs <= 0 || !double.IsFinite(result.RttMs)) return false;
            _preferred = method;
            _misses = 0;
            publish(result.RttMs);
            return true;
        }

        if (_preferred is { } selected)
        {
            if (Accept(selected, await TryAsync(selected, ct).ConfigureAwait(false))) return;
        }
        else
        {
            // 首轮并行发现，优先使用先返回的有效应答。同一轮多个任务已完成时按 Methods 顺序选择。
            // 立即发布首包；未选中的探测也必须等它们结束，不能遗留接收任务或跨周期重叠。
            using var round = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var probes = Methods.Select(method => (Method: method, Task: TryAsync(method, round.Token))).ToList();
            try
            {
                while (probes.Count > 0)
                {
                    var done = await Task.WhenAny(probes.Select(p => p.Task)).ConfigureAwait(false);
                    var index = probes.FindIndex(p => p.Task == done);
                    var method = probes[index].Method;
                    probes.RemoveAt(index);
                    if (Accept(method, await done.ConfigureAwait(false))) return;
                }
            }
            finally
            {
                round.Cancel();
                await Task.WhenAll(probes.Select(p => p.Task)).ConfigureAwait(false);
            }
        }

        ct.ThrowIfCancellationRequested();
        if (++_misses == 3)
        {
            _preferred = null;
            unavailable();
        }
    }
}
