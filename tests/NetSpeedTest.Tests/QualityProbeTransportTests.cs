using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NetSpeedTest.Services.Net;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class QualityProbeTransportTests
{
    [Fact]
    public async Task Windows_bound_echo_matches_system_loopback_or_reports_local_policy_denial()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await QualityProbeTransport.ProbeAsync(IPAddress.Loopback, IPAddress.Loopback, ProbeMethod.Icmp, limit.Token);
        // 某些 Windows 环境会拒绝测试进程发送 ICMP。只在独立的框架 Ping 同样报告
        // ERROR_ACCESS_DENIED 时验证本地失败；实际超时、错误响应或其他异常仍会使测试失败。
        using var reference = new Ping();
        try { Assert.Equal(IPStatus.Success, reference.Send(IPAddress.Loopback, 1000).Status); }
        catch (PingException ex) when (ex.GetBaseException() is Win32Exception { NativeErrorCode: 5 })
        {
            Assert.Equal(new ProbeResult(ProbeOutcome.LocalFailure), result);
            return;
        }
        Assert.Equal(ProbeOutcome.Reply, result.Outcome);
        Assert.True(result.RttMs > 0);
    }

    [Fact]
    public void Echo_accepts_only_a_success_from_the_target_and_preserves_submillisecond_timing()
    {
        const uint target = 1, gateway = 2;
        Assert.Equal(new ProbeResult(ProbeOutcome.Reply, 0.25), QualityProbeTransport.ClassifyEcho(target, target, 0, 0, 0.25));
        Assert.Equal(new ProbeResult(ProbeOutcome.Reply, 12), QualityProbeTransport.ClassifyEcho(target, target, 0, 12, 12.3));
        Assert.Equal(ProbeOutcome.LocalFailure, QualityProbeTransport.ClassifyEcho(target, gateway, 0, 1, 1).Outcome);
        Assert.Equal(ProbeOutcome.LocalFailure, QualityProbeTransport.ClassifyEcho(target, target, 11003, 1, 1).Outcome);
        Assert.Equal(ProbeOutcome.Timeout, QualityProbeTransport.ClassifyEcho(target, 0, 11010, 0, 1000).Outcome);
    }

    [Fact]
    public async Task Invalid_addresses_never_fall_back_to_default_route_and_cancellation_wins()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        foreach (var method in Enum.GetValues<ProbeMethod>())
        {
            foreach (var ip in new[] { IPAddress.Any, IPAddress.IPv6Loopback, IPAddress.Broadcast })
            {
                Assert.Equal(ProbeOutcome.LocalFailure,
                    (await QualityProbeTransport.ProbeAsync(ip, IPAddress.Loopback, method, default)).Outcome);
                Assert.Equal(ProbeOutcome.LocalFailure,
                    (await QualityProbeTransport.ProbeAsync(IPAddress.Loopback, ip, method, default)).Outcome);
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                QualityProbeTransport.ProbeAsync(IPAddress.Loopback, IPAddress.Loopback, method, cancel.Token));
        }
    }

    [Fact]
    public async Task Tcp_round_trip_requires_a_completed_handshake_from_the_bound_address()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var probe = QualityProbeTransport.ProbeSocketAsync(IPAddress.Loopback, (IPEndPoint)listener.LocalEndpoint,
            ProtocolType.Tcp, limit.Token);
        using var peer = await listener.AcceptTcpClientAsync(limit.Token);
        var result = await probe;
        Assert.Equal(IPAddress.Loopback, ((IPEndPoint)peer.Client.RemoteEndPoint!).Address);
        Assert.Equal(ProbeOutcome.Reply, result.Outcome);
        Assert.True(result.RttMs > 0);
    }
}
