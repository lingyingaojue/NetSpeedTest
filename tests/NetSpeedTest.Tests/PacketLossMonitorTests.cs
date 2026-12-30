using System.Net;
using System.Net.Sockets;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Net;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class PacketLossMonitorTests
{
    private static readonly IPAddress Source = IPAddress.Parse("192.0.2.1");
    private static readonly IPAddress Target = IPAddress.Parse("192.0.2.2");
    private static Task NoDelay(int _, CancellationToken ct) => Task.CompletedTask;
    private static Task<ProbeResult> Result(ProbeOutcome outcome) => Task.FromResult(new ProbeResult(outcome));

    [Fact]
    public async Task Each_bound_increment_reaches_both_subscribers_once_and_unconfirmed_batches_are_excluded()
    {
        var adapter = new NetworkAdapterInfo { Id = "a", IPAddress = Source.ToString() };
        var totals = new List<PacketLossSample>();
        var rows = new List<(NetworkAdapterInfo Adapter, PacketLossSample Sample)>();
        var metrics = new MultiNicMetricCallbacks { OnPacketLoss = (a, s) => rows.Add((a, s)) };
        var publish = SpeedTestService.BindPacketLoss(adapter, totals.Add, metrics);
        Assert.Null(SpeedTestService.BindPacketLoss(adapter, null, null));
        Assert.Equal(Source, SpeedTestService.GetAdapterSourceIp([adapter]));
        var monitor = new PacketLossMonitor(Source, Target, "test", publish!);
        static Task<ProbeResult> Timeout(IPAddress source, IPAddress destination, ProbeMethod method, CancellationToken ct) =>
            Result(ProbeOutcome.Timeout);
        await monitor.RunBatchAsync(default, Timeout, NoDelay);
        Assert.Empty(totals); // 两种协议均未响应，不能把屏蔽探测当作 100% 丢包。

        int i = 0;
        await monitor.RunBatchAsync(default, (source, destination, method, ct) =>
        {
            Assert.Equal(Source, source);
            Assert.Equal(Target, destination);
            Assert.Equal(ProbeMethod.Icmp, method);
            return Result(i++ switch
            {
                0 => throw new SocketException((int)SocketError.AddressNotAvailable),
                2 or 3 => ProbeOutcome.Reply,
                _ => ProbeOutcome.Timeout
            });
        }, NoDelay);
        Assert.Equal(5, i);
        Assert.Equal((2, 1), (totals[0].Sent, totals[0].Received));
        var counter = new PacketLossCounter();
        totals.ForEach(counter.Add);
        Assert.Equal((4L, 2L, (double?)50), counter.Snapshot);

        await monitor.RunBatchAsync(default, Timeout, NoDelay);
        Assert.Equal(9, totals.Sum(s => s.Sent));
        Assert.Equal(2, totals.Sum(s => s.Received));
        Assert.All(totals.TakeLast(5), sample => Assert.Equal(100d, sample.Percent));
        Assert.All(totals, sample => Assert.Equal("ICMP", sample.Method));
        Assert.Equal(totals.Select(s => (adapter, s)), rows);
        var other = new PacketLossMonitor(IPAddress.Parse("192.0.2.3"), Target, "test", totals.Add);
        await other.RunBatchAsync(default, Timeout, NoDelay);
        Assert.Equal(rows.Count, totals.Count);
    }

    [Fact]
    public async Task Udp_fallback_uses_its_own_denominator_and_stays_selected_after_confirmation()
    {
        var samples = new List<PacketLossSample>();
        var monitor = new PacketLossMonitor(Source, Target, "host", samples.Add);
        int icmp = 0, udp = 0;
        await monitor.RunBatchAsync(default, (_, _, method, _) =>
        {
            if (method == ProbeMethod.Icmp)
            {
                icmp++;
                return Result(ProbeOutcome.Timeout);
            }
            Assert.Equal(5, icmp);
            Assert.Equal(ProbeMethod.Udp, method);
            return Result(udp++ switch
            {
                0 => ProbeOutcome.LocalFailure,
                1 => ProbeOutcome.Timeout,
                _ => ProbeOutcome.Reply
            });
        }, NoDelay);
        Assert.Equal(5, udp);
        var counter = new PacketLossCounter();
        samples.ForEach(counter.Add);
        Assert.Equal((4L, 3L, (double?)25), counter.Snapshot);
        Assert.All(samples, s => Assert.Equal(("host", "UDP"), (s.Target, s.Method)));

        samples.Clear();
        await monitor.RunBatchAsync(default, (_, _, method, _) =>
        {
            Assert.Equal(ProbeMethod.Udp, method);
            return Result(ProbeOutcome.LocalFailure);
        }, NoDelay);
        Assert.Empty(samples);
        await monitor.RunBatchAsync(default, (_, _, method, _) =>
        {
            Assert.Equal(ProbeMethod.Udp, method);
            return Result(ProbeOutcome.Timeout);
        }, NoDelay);
        Assert.Equal(5, samples.Sum(s => s.Sent));
        Assert.Equal(0, samples.Sum(s => s.Received));
    }

    [Fact]
    public async Task Staggered_probes_overlap_and_cancel_waits_for_late_replies_without_publishing_them()
    {
        using var cancel = new CancellationTokenSource();
        var delays = new List<int>();
        var pending = new List<TaskCompletionSource<ProbeResult>>();
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var samples = new List<PacketLossSample>();
        var monitor = new PacketLossMonitor(Source, Target, "test", sample =>
        {
            samples.Add(sample);
            published.TrySetResult();
        });
        var batch = monitor.RunBatchAsync(cancel.Token, (_, _, _, _) =>
        {
            var reply = new TaskCompletionSource<ProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Add(reply);
            return reply.Task;
        }, (ms, _) => { delays.Add(ms); return Task.CompletedTask; });

        Assert.Equal(new[] { 50, 100, 150, 200 }, delays);
        Assert.Equal(5, pending.Count);
        pending[4].SetResult(new ProbeResult(ProbeOutcome.Reply));
        await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        Assert.False(batch.IsCompleted);
        foreach (var item in pending.Take(4)) item.SetResult(new ProbeResult(ProbeOutcome.Reply));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => batch);
        var measured = Assert.Single(samples);
        Assert.Equal((1, 1), (measured.Sent, measured.Received));
    }

    [Fact]
    public async Task Cancellation_during_dispatch_preserves_confirmed_results_and_stops_new_sends()
    {
        using var cancel = new CancellationTokenSource();
        var samples = new List<PacketLossSample>();
        var monitor = new PacketLossMonitor(Source, Target, "test", samples.Add);
        int i = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitor.RunBatchAsync(cancel.Token, (_, _, _, _) =>
        {
            if (++i == 4) cancel.Cancel();
            return Result(i == 2 ? ProbeOutcome.Reply : ProbeOutcome.Timeout);
        }, NoDelay));
        Assert.Equal(4, i);
        Assert.Equal(3, samples.Sum(s => s.Sent));
        Assert.Equal(1, samples.Sum(s => s.Received));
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
