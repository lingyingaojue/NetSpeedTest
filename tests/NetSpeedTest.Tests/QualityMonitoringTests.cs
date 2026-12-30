using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Net;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class QualityMonitoringTests
{
    private static readonly IPAddress Local = IPAddress.Parse("192.0.2.10");
    private static readonly IPAddress Gateway = IPAddress.Parse("192.0.2.1");
    private static readonly IPAddress Wan = IPAddress.Parse("8.8.8.8");
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Discovery_publishes_one_early_reply_but_drains_every_other_probe_before_returning()
    {
        var monitor = new LatencyMonitor(Local, Wan);
        var pending = new Dictionary<ProbeMethod, TaskCompletionSource<ProbeResult>>();
        var published = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int replies = 0;
        var sample = monitor.SampleAsync(rtt => { replies++; published.TrySetResult(rtt); },
            () => Assert.Fail("Unexpected invalidation"), default, (_, _, method, token) =>
            {
                token.Register(() => cancelled.TrySetResult());
                pending[method] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                return pending[method].Task;
            });
        Assert.Equal(4, pending.Count);
        pending[ProbeMethod.Tcp443].SetResult(new(ProbeOutcome.Reply, 5.25));
        Assert.Equal(5.25, await published.Task.WaitAsync(Limit));
        await cancelled.Task.WaitAsync(Limit);
        Assert.False(sample.IsCompleted);
        foreach (var reply in pending.Values) reply.TrySetResult(new(ProbeOutcome.Reply, 6));
        await sample.WaitAsync(Limit);
        Assert.Equal(1, replies);
    }

    [Fact]
    public async Task Three_preferred_protocol_failures_invalidate_live_values_once_and_allow_rediscovery()
    {
        var monitor = new LatencyMonitor(Local, Wan);
        var calls = new List<ProbeMethod>();
        var samples = new List<double>();
        int expired = 0;
        Task Round(ProbeMethod? success) => monitor.SampleAsync(samples.Add, () => expired++, default,
            (_, _, method, _) =>
            {
                calls.Add(method);
                return Task.FromResult(method == success ? new ProbeResult(ProbeOutcome.Reply, 9) :
                    method == ProbeMethod.Icmp ? new ProbeResult(ProbeOutcome.Reply, double.NaN) : new(ProbeOutcome.Timeout));
            });
        await Round(ProbeMethod.Udp);
        calls.Clear();
        await Round(null);
        await Round(null);
        Assert.Equal(0, expired);
        await Round(null);
        Assert.Equal(1, expired);
        Assert.Equal(Enumerable.Repeat(ProbeMethod.Udp, 3), calls);
        await Round(null);
        await Round(ProbeMethod.Tcp80);
        Assert.Equal(1, expired);
        calls.Clear();
        await Round(ProbeMethod.Tcp80);
        Assert.Equal(ProbeMethod.Tcp80, Assert.Single(calls));
        Assert.Equal(new[] { 9d, 9d, 9d }, samples);
    }

    [Fact]
    public async Task Resolver_retries_until_success_then_reuses_the_same_address_and_never_overlaps()
    {
        using var cancel = new CancellationTokenSource(Limit);
        int resolves = 0, samples = 0, inFlight = 0, peak = 0;
        var addresses = new List<IPAddress>();
        await SpeedTestService.PollTargetAsync("offline.example", 5, async (ip, elapsed) =>
        {
            peak = Math.Max(peak, ++inFlight);
            addresses.Add(ip);
            await Task.Delay(20);
            inFlight--;
            if (++samples == 2) cancel.Cancel();
            return SpeedTestService.NextDue(elapsed, 5);
        }, cancel.Token, (_, _) => Task.FromResult<IPAddress?>(++resolves == 1 ? null : Wan));
        Assert.Equal(2, resolves);
        Assert.Equal(new[] { Wan, Wan }, addresses);
        Assert.Equal(1, peak);
        Assert.Equal(1000, SpeedTestService.NextDue(500, 500));
        Assert.Equal(2500, SpeedTestService.NextDue(2400, 500));
    }

    [Fact]
    public async Task Same_target_shares_one_discovery_but_respects_independent_intervals()
    {
        using var client = new HttpClient();
        using var stop = new CancellationTokenSource(Limit);
        var calls = new ConcurrentQueue<ProbeMethod>();
        var service = new SpeedTestService(client, new(), new() { LatencyPollIntervalMs = 10000, JitterPollIntervalMs = 500 })
        {
            QualityProbe = (_, _, method, _) =>
            {
                calls.Enqueue(method);
                return Task.FromResult(new ProbeResult(ProbeOutcome.Reply, calls.Count));
            }
        };
        var wan = new List<double>();
        var jitter = new List<double>();
        await service.StartQualityMonitoring([new() { IPAddress = Local.ToString() }], null, stop.Token,
            null, wan.Add, value => { jitter.Add(value); if (jitter.Count == 2) stop.Cancel(); }, null);
        Assert.Equal(new[] { 1d }, wan);
        Assert.Equal(new[] { 1d, 5d }, jitter);
        Assert.Equal(5, calls.Count);
        Assert.Equal(ProbeMethod.Icmp, calls.Last());
    }

    private sealed class WaitForCancel : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException();
        }
    }

    [Theory]
    [InlineData(TestMode.Download)]
    [InlineData(TestMode.Upload)]
    [InlineData(TestMode.Full)]
    public async Task All_modes_bind_quality_to_the_selected_card_and_stop_with_the_test(TestMode mode)
    {
        using var client = new HttpClient(new WaitForCancel());
        using var stop = new CancellationTokenSource(Limit);
        var adapter = new NetworkAdapterInfo { Id = "offline", IPAddress = Local.ToString(), Gateway = Gateway.ToString() };
        var pairs = new ConcurrentQueue<(IPAddress Source, IPAddress Target)>();
        var service = new SpeedTestService(client, new(), new() { AdaptiveThreadsEnabled = false, ThreadRampUpMs = 0 })
        {
            QualityProbe = (source, target, _, _) =>
            {
                pairs.Enqueue((source, target));
                return Task.FromResult(new ProbeResult(ProbeOutcome.Reply, target.Equals(Gateway) ? 2 : 20));
            }
        };
        var starts = new List<NetworkAdapterInfo>();
        service.QualityStateChanged += (card, signal) => { if (signal == QualitySignal.Started) starts.Add(card); };
        var readings = new ConcurrentDictionary<string, double>();
        void Record(string key, double value)
        {
            readings[key] = value;
            if (readings.Count == 4) stop.Cancel();
        }
        const string url = "https://offline.example/";
        var run = service.RunFullTestAsync(mode == TestMode.Upload ? [] : [url], mode == TestMode.Download ? [] : [url],
            2, [adapter], "test", gateway: "192.0.2.99", onLatency: x => Record("lan", x),
            onWanLatency: x => Record("wan", x), onJitter: x => Record("rtt", x),
            onPacketLoss: x => Record("received", x.Received), ct: stop.Token, client: client);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Same(adapter, Assert.Single(starts));
        Assert.Equal(2, readings["lan"]);
        Assert.Equal(20, readings["wan"]);
        Assert.Equal(20, readings["rtt"]);
        Assert.Equal(1, readings["received"]);
        Assert.All(pairs, pair =>
        {
            Assert.Equal(Local, pair.Source);
            Assert.True(pair.Target.Equals(Gateway) || pair.Target.Equals(Wan));
        });
    }
}
