using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace NetSpeedTest.Services.Net;

/// <summary>一次源地址绑定的探测。DNS、协议选择和跨次统计都在调用方完成。</summary>
internal static class QualityProbeTransport
{
    private const int TimeoutMs = 1000;
    private const int IpRequestTimedOut = 11010;
    private static readonly byte[] Payload = [0];

    internal static async Task<ProbeResult> ProbeAsync(IPAddress source, IPAddress target,
        ProbeMethod method, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!IsUnicastV4(source) || !IsUnicastV4(target)) return new(ProbeOutcome.LocalFailure);

        var result = method switch
        {
            // 同步原生调用不能阻塞其他探测。取消时等待原生超时收尾，不能提前释放回复缓冲区。
            ProbeMethod.Icmp => await Task.Run(() => SendEcho(source, target, ct), ct).ConfigureAwait(false),
            ProbeMethod.Udp => await ProbeSocketAsync(source, new(target, 33434), ProtocolType.Udp, ct).ConfigureAwait(false),
            ProbeMethod.Tcp443 => await ProbeSocketAsync(source, new(target, 443), ProtocolType.Tcp, ct).ConfigureAwait(false),
            ProbeMethod.Tcp80 => await ProbeSocketAsync(source, new(target, 80), ProtocolType.Tcp, ct).ConfigureAwait(false),
            _ => new ProbeResult(ProbeOutcome.LocalFailure)
        };
        ct.ThrowIfCancellationRequested();
        return result;
    }

    private static bool IsUnicastV4(IPAddress ip) =>
        ip.AddressFamily == AddressFamily.InterNetwork && ip.GetAddressBytes()[0] is > 0 and < 224;

    private static double ElapsedMs(long start) =>
        Math.Max(1d / TimeSpan.TicksPerMillisecond, Stopwatch.GetElapsedTime(start).TotalMilliseconds);

    internal static async Task<ProbeResult> ProbeSocketAsync(IPAddress source, IPEndPoint target,
        ProtocolType protocol, CancellationToken ct, int timeoutMs = TimeoutMs)
    {
        ct.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeoutMs);
        var token = deadline.Token;
        var sent = false;
        try
        {
            // 每次新建并绑定独立端口。直接取消并等待底层 I/O，不能用 WhenAny 丢下旧的接收任务。
            var udp = protocol == ProtocolType.Udp;
            using var socket = new Socket(AddressFamily.InterNetwork, udp ? SocketType.Dgram : SocketType.Stream, protocol);
            socket.Bind(new IPEndPoint(source, 0));
            long start;
            if (udp)
            {
                await socket.ConnectAsync(target, token).ConfigureAwait(false);
                var buffer = new byte[2048];
                start = Stopwatch.GetTimestamp();
                if (await socket.SendAsync(Payload, SocketFlags.None, token).ConfigureAwait(false) != Payload.Length)
                    return new(ProbeOutcome.LocalFailure);
                sent = true;
                try { await socket.ReceiveAsync(buffer, SocketFlags.None, token).ConfigureAwait(false); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // Windows 已连接 UDP 套接字收到 ICMP Port Unreachable，和收到数据报一样证明可达。
                }
            }
            else
            {
                start = Stopwatch.GetTimestamp();
                sent = true;
                await socket.ConnectAsync(target, token).ConfigureAwait(false);
            }

            token.ThrowIfCancellationRequested();
            return new(ProbeOutcome.Reply, ElapsedMs(start));
        }
        catch (OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return new(sent ? ProbeOutcome.Timeout : ProbeOutcome.LocalFailure);
        }
        catch (SocketException ex)
        {
            ct.ThrowIfCancellationRequested();
            return new(sent && ex.SocketErrorCode == SocketError.TimedOut ? ProbeOutcome.Timeout : ProbeOutcome.LocalFailure);
        }
    }

    private static ProbeResult SendEcho(IPAddress source, IPAddress target, CancellationToken ct)
    {
        var handle = IcmpCreateFile();
        if (handle == 0 || handle == -1) return new(ProbeOutcome.LocalFailure);
        try
        {
            // IPAddr 的内存字节顺序与 GetAddressBytes 一致。回复预留结构体、载荷和 ICMP 错误空间。
            var src = BitConverter.ToUInt32(source.GetAddressBytes());
            var dst = BitConverter.ToUInt32(target.GetAddressBytes());
            var reply = new byte[128];
            ct.ThrowIfCancellationRequested();
            var start = Stopwatch.GetTimestamp();
            var count = IcmpSendEcho2Ex(handle, 0, 0, 0, src, dst, Payload, (ushort)Payload.Length,
                0, reply, (uint)reply.Length, TimeoutMs);
            if (count == 0)
                return new(Marshal.GetLastPInvokeError() == IpRequestTimedOut ? ProbeOutcome.Timeout : ProbeOutcome.LocalFailure);

            // ICMP_ECHO_REPLY 前三项在 x86/x64 上均为 Address、Status、RoundTripTime 三个 DWORD。
            return ClassifyEcho(dst, BitConverter.ToUInt32(reply, 0), BitConverter.ToUInt32(reply, 4),
                BitConverter.ToUInt32(reply, 8), ElapsedMs(start));
        }
        finally { IcmpCloseHandle(handle); }
    }

    internal static ProbeResult ClassifyEcho(uint target, uint responder, uint status, uint rtt, double elapsedMs)
    {
        if (status == IpRequestTimedOut) return new(ProbeOutcome.Timeout);
        // 中间网关返回的不可达/TTL 超时不是目标的 Echo Reply。系统将亚毫秒 RTT 截为 0 时用高精度计时。
        if (status != 0 || responder != target) return new(ProbeOutcome.LocalFailure);
        return new(ProbeOutcome.Reply, rtt == 0 ? elapsedMs : rtt);
    }

    [DllImport("iphlpapi.dll")]
    private static extern nint IcmpCreateFile();

    [DllImport("iphlpapi.dll")]
    private static extern bool IcmpCloseHandle(nint handle);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint IcmpSendEcho2Ex(nint handle, nint completionEvent, nint apcRoutine, nint context,
        uint source, uint destination, byte[] data, ushort size, nint options, [Out] byte[] reply, uint replySize, uint timeout);
}
