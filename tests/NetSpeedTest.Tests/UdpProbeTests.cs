using System.Net;
using System.Net.Sockets;
using NetSpeedTest.Services.Net;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class UdpProbeTests
{
    private static Task<ProbeResult> Probe(UdpClient server, CancellationToken ct, int timeoutMs = 1000) =>
        QualityProbeTransport.ProbeSocketAsync(IPAddress.Loopback, (IPEndPoint)server.Client.LocalEndPoint!,
            ProtocolType.Udp, ct, timeoutMs);

    [Fact]
    public async Task Connected_udp_accepts_a_datagram_from_the_bound_peer()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var probe = Probe(server, limit.Token);
        var request = await server.ReceiveAsync(limit.Token);
        Assert.Equal(IPAddress.Loopback, request.RemoteEndPoint.Address);
        await server.SendAsync(new byte[] { 1 }, request.RemoteEndPoint, limit.Token);
        var result = await probe;
        Assert.Equal(ProbeOutcome.Reply, result.Outcome);
        Assert.True(result.RttMs > 0);
    }

    [Fact]
    public async Task Windows_closed_udp_port_reports_reachability_not_loss()
    {
        // 已连接 UDP 接收端将 ICMP Port Unreachable 表示为 ConnectionReset。
        if (!OperatingSystem.IsWindows()) return;
        IPEndPoint closed;
        using (var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            closed = (IPEndPoint)server.Client.LocalEndPoint!;
        var result = await QualityProbeTransport.ProbeSocketAsync(IPAddress.Loopback, closed, ProtocolType.Udp, default);
        Assert.Equal(ProbeOutcome.Reply, result.Outcome);
        Assert.True(result.RttMs > 0);
    }

    [Fact]
    public async Task Timeout_releases_the_port_and_a_late_datagram_cannot_complete_the_next_probe()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var first = Probe(server, limit.Token, timeoutMs: 150);
        var old = await server.ReceiveAsync(limit.Token);
        Assert.Equal(ProbeOutcome.Timeout, (await first).Outcome);

        // 旧端口必须能立即重新绑定；将迟到包确实发到该端口，避免靠 sleep 猜测收发顺序。
        using var retired = new UdpClient(old.RemoteEndPoint);
        var second = Probe(server, limit.Token);
        var next = await server.ReceiveAsync(limit.Token);
        Assert.NotEqual(old.RemoteEndPoint, next.RemoteEndPoint);
        await server.SendAsync(old.Buffer, old.RemoteEndPoint, limit.Token);
        await retired.ReceiveAsync(limit.Token);
        Assert.False(second.IsCompleted);
        await server.SendAsync(next.Buffer, next.RemoteEndPoint, limit.Token);
        Assert.Equal(ProbeOutcome.Reply, (await second).Outcome);
    }

    [Fact]
    public async Task Cancellation_during_receive_releases_the_socket_without_reporting_a_timeout()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var probe = Probe(server, cancel.Token, timeoutMs: 3000);
        var pending = await server.ReceiveAsync(limit.Token);
        cancel.Cancel();
        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
        Assert.Equal(cancel.Token, ex.CancellationToken);
        using var rebound = new UdpClient(pending.RemoteEndPoint);
        Assert.Equal(pending.RemoteEndPoint, rebound.Client.LocalEndPoint);
    }
}
