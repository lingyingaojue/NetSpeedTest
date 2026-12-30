using System.Net;
using System.Net.Sockets;
using NetSpeedTest.Models;

namespace NetSpeedTest.Services.Net;

/// <summary>一个实例只用于本次测速的一对源、目标地址，由调用方串行启动各批次。</summary>
internal sealed class PacketLossMonitor(IPAddress sourceIp, IPAddress targetIp, string target, Action<PacketLossSample> publish)
{
    private ProbeMethod? _confirmed;

    internal async Task RunBatchAsync(CancellationToken ct,
        Func<IPAddress, IPAddress, ProbeMethod, CancellationToken, Task<ProbeResult>>? probe = null,
        Func<int, CancellationToken, Task>? delay = null)
    {
        probe ??= QualityProbeTransport.ProbeAsync;
        delay ??= Task.Delay;

        await MeasureAsync(_confirmed ?? ProbeMethod.Icmp).ConfigureAwait(false);
        // 已确认的协议即使整批超时也必须计入丢包，不可换协议重测来掩盖失败。
        if (_confirmed == null) await MeasureAsync(ProbeMethod.Udp).ConfigureAwait(false);

        async Task MeasureAsync(ProbeMethod method)
        {
            var sync = new object();
            int pending = 0;

            async Task SendAsync(int index)
            {
                if (index > 0) await delay(index * 50, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                ProbeResult result;
                try { result = await probe(sourceIp, targetIp, method, ct).ConfigureAwait(false); }
                catch (SocketException) { return; } // 本地绑定、发送失败不进入分母。
                if (result.Outcome == ProbeOutcome.LocalFailure) return;

                lock (sync)
                {
                    ct.ThrowIfCancellationRequested();
                    // 仅暂存本协议、本批的超时。第一次收到回复后按增量发布，
                    // 中途停止可保留已完成的测量，不必在取消后再补发整批。
                    pending++;
                    bool received = result.Outcome == ProbeOutcome.Reply;
                    if (received) _confirmed = method;
                    if (_confirmed == null) return;
                    publish(new PacketLossSample
                    {
                        Sent = pending, Received = received ? 1 : 0, Target = target,
                        Method = method == ProbeMethod.Icmp ? "ICMP" : "UDP"
                    });
                    pending = 0;
                }
            }

            // 发送间隔不依赖前一包的等待时间；取消时也等所有在途探测真正结束。
            await Task.WhenAll(Enumerable.Range(0, 5).Select(SendAsync)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
    }
}
