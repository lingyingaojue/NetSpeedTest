using System.Net;
using System.Net.Sockets;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using Xunit;
using Outcome = NetSpeedTest.Services.SpeedTestService.UdpProbeOutcome;

namespace NetSpeedTest.Tests;

public sealed class PacketLossMonitorTests
{
    private static readonly IPAddress Source = IPAddress.Parse("192.0.2.1");
    private static readonly IPAddress Target = IPAddress.Parse("192.0.2.2");
    private static Task NoDelay(int _, CancellationToken ct) => Task.CompletedTask;

    [Fact]
    public async Task Only_completed_and_bound_samples_are_published_once_per_subscriber()
    {
        var adapter = new NetworkAdapterInfo { Id = "a", IPAddress = Source.ToString() };
        var totals = new List<PacketLossSample>();
        var rows = new List<(NetworkAdapterInfo Adapter, PacketLossSample Sample)>();
        var metrics = new MultiNicMetricCallbacks { OnPacketLoss = (a, s) => rows.Add((a, s)) };
        var publish = SpeedTestService.BindPacketLoss(adapter, totals.Add, metrics);
        Assert.Null(SpeedTestService.BindPacketLoss(adapter, null, null));
        Assert.Equal(Source, SpeedTestService.GetAdapterSourceIp([adapter]));
        var monitor = new SpeedTestService.PacketLossMonitor(Source, Target, "test", publish!);
        static Task<Outcome> Timeout(IPAddress source, IPAddress destination, CancellationToken ct) =>
            Task.FromResult(Outcome.Timeout);
        await monitor.RunBatchAsync(default, Timeout, NoDelay);
        Assert.Empty(totals); // 目标从未响应，不能把屏蔽 UDP 当作 100% 丢包。

        int i = 0;
        await monitor.RunBatchAsync(default, (source, destination, ct) =>
        {
            Assert.Equal(Source, source);
            Assert.Equal(Target, destination);
            return Task.FromResult(i++ switch
            {
                0 => throw new SocketException((int)SocketError.AddressNotAvailable),
                1 => Outcome.Response,
                2 => Outcome.PortUnreachable,
                _ => Outcome.Timeout
            });
        }, NoDelay);
        var measured = Assert.Single(totals);
        Assert.Equal(4, measured.Sent);
        Assert.Equal(2, measured.Received);
        Assert.Equal(50d, measured.Percent);
        Assert.Equal((adapter, measured), Assert.Single(rows));

        await monitor.RunBatchAsync(default, Timeout, NoDelay);
        Assert.Equal(100d, totals[1].Percent);
        var other = new SpeedTestService.PacketLossMonitor(IPAddress.Parse("192.0.2.3"), Target, "test", totals.Add);
        await other.RunBatchAsync(default, Timeout, NoDelay);
        Assert.Equal(2, totals.Count);
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public async Task Cancelled_final_probe_discards_partial_batch()
    {
        using var cancel = new CancellationTokenSource();
        var samples = new List<PacketLossSample>();
        var monitor = new SpeedTestService.PacketLossMonitor(Source, Target, "test", samples.Add);
        int i = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitor.RunBatchAsync(cancel.Token, (_, _, _) =>
        {
            if (++i == 5) cancel.Cancel();
            return Task.FromResult(Outcome.Response);
        }, NoDelay));
        Assert.Empty(samples);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0.0.0.0")]
    [InlineData("127.0.0.1")]
    [InlineData("169.254.1.2")]
    [InlineData("::1")]
    [InlineData("224.0.0.1")]
    public void Invalid_sources_do_not_select_the_default_route(string? address) =>
        Assert.Null(SpeedTestService.GetAdapterSourceIp([new() { IPAddress = address }]));
}
