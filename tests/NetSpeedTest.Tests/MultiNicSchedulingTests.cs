using System.Collections.Concurrent;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using Xunit;

namespace NetSpeedTest.Tests;

public class MultiNicSchedulingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Theory]
    [InlineData(64, 0, 1, 2)]
    [InlineData(64, 2, 1, 2)]
    [InlineData(64, 3, 1, 3)]
    [InlineData(64, 5, 2, 2)]
    [InlineData(128, 16, 8, 2)]
    [InlineData(3, 25, 3, 8)]
    public async Task Fixed_BoundsActualStartsAndPreservesInputOrder(
        int count, int budget, int slots, int perNic)
    {
        var full = Signal();
        var release = Signal();
        int active = 0, peak = 0, started = 0;
        var sync = new object();
        async Task<SpeedTestResult> Run(int index, int threads, int adaptiveCap)
        {
            Assert.Equal(perNic, threads);
            Assert.Equal(0, adaptiveCap);
            lock (sync)
            {
                started++;
                active += threads;
                peak = Math.Max(peak, active);
                if (started == slots) full.TrySetResult();
            }
            try
            {
                await release.Task;
                await Task.Yield();
                return new SpeedTestResult { Id = index };
            }
            finally { lock (sync) active -= threads; }
        }

        var run = SpeedTestService.ScheduleNicTestsAsync(count, budget, 0, Run, CancellationToken.None,
            (_, _) => throw new InvalidOperationException("固定模式不应错峰"));
        try
        {
            await full.Task.WaitAsync(Timeout);
            lock (sync) Assert.Equal(slots, started);
        }
        finally { release.TrySetResult(); }

        var results = await run.WaitAsync(Timeout);
        Assert.Equal(Enumerable.Range(0, count), results.Select(r => r.Id));
        Assert.Equal(count, started);
        Assert.Equal(slots * perNic, peak);
        Assert.Equal(0, active);
    }

    [Fact]
    public async Task Adaptive_UsesIndependentBudgetAndWaitsForStaggerBeforeStarting()
    {
        var delays = new Dictionary<int, TaskCompletionSource>();
        var started = new ConcurrentQueue<int>();
        var finish = Signal();
        var allStarted = Signal();
        Task Delay(int ms, CancellationToken token)
        {
            var signal = Signal();
            delays.Add(ms, signal);
            return signal.Task.WaitAsync(token);
        }

        var run = SpeedTestService.ScheduleNicTestsAsync(3, 2, 1024, async (index, _, cap) =>
        {
            Assert.Equal(341, cap);
            started.Enqueue(index);
            if (started.Count == 3) allStarted.TrySetResult();
            await finish.Task;
            return new SpeedTestResult { Id = index };
        }, CancellationToken.None, Delay);
        try
        {
            Assert.Equal(new[] { 0 }, started);
            Assert.Equal(new[] { 300, 600 }, delays.Keys);
            foreach (var signal in delays.Values) signal.SetResult();
            await allStarted.Task.WaitAsync(Timeout);
        }
        finally { finish.TrySetResult(); }
        var results = await run.WaitAsync(Timeout);
        Assert.Equal(new[] { 0, 1, 2 }, results.Select(r => r.Id));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(64)]
    public async Task Cancel_DrainsStartedWorkWithoutLaunchingQueuedOrStaggeredNics(int adaptiveMax)
    {
        using var cts = new CancellationTokenSource();
        var draining = Signal();
        var release = Signal();
        var started = new ConcurrentQueue<int>();
        var delays = new ConcurrentQueue<int>();
        var run = SpeedTestService.ScheduleNicTestsAsync(32, 2, adaptiveMax, async (index, _, _) =>
        {
            started.Enqueue(index);
            try { await Task.Delay(System.Threading.Timeout.Infinite, cts.Token); }
            finally
            {
                draining.TrySetResult();
                await release.Task;
            }
            return new SpeedTestResult();
        }, cts.Token, (ms, ct) =>
        {
            delays.Enqueue(ms);
            return Task.Delay(System.Threading.Timeout.Infinite, ct);
        });

        cts.Cancel();
        try
        {
            await draining.Task.WaitAsync(Timeout);
            Assert.False(run.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Timeout));
        Assert.Equal(new[] { 0 }, started);
        Assert.Equal(Enumerable.Range(1, Math.Max(0, adaptiveMax / 8 - 1)).Select(i => 300 * i), delays);
    }

    [Fact]
    public async Task PreCanceled_DoesNotStartAnyWork()
    {
        var run = SpeedTestService.ScheduleNicTestsAsync(5, 4, 0,
            (_, _, _) => throw new InvalidOperationException("取消后仍启动了测速"), new CancellationToken(true));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Timeout));
    }

    [Fact]
    public void Progress_KeepsThreeIndependentCumulativeCountersAndDropsFinishedRates()
    {
        (double rate, long bytes) dl = default, ul = default;
        long total = 0;
        var progress = new SpeedTestService.MultiNicProgress(2,
            (_, r, b) => dl = (r, b), (_, r, b) => ul = (r, b), b => total = b);
        progress.Total(0, 1000);
        progress.Total(1, 2000);
        progress.Download(0, 1, 50, 100);
        progress.Upload(0, 1, 20, 40);
        progress.Download(1, 1, 80, 200);
        progress.Upload(1, 1, 10, 60);
        Assert.Equal((130d, 300L), dl);
        Assert.Equal((30d, 100L), ul);
        Assert.Equal(3000, total);

        progress.Finish(0);
        progress.Download(1, 2, 90, 250);
        progress.Upload(1, 2, 15, 110);
        progress.Total(1, 2200);
        Assert.Equal((90d, 350L), dl);
        Assert.Equal((15d, 150L), ul);
        Assert.Equal(3200, total);
    }

    [Fact]
    public async Task ConcurrentProgress_PublishesEachSnapshotInOrder()
    {
        const int count = 16, samples = 100;
        var downloads = new ConcurrentQueue<long>();
        var uploads = new ConcurrentQueue<long>();
        var totals = new ConcurrentQueue<long>();
        var progress = new SpeedTestService.MultiNicProgress(count,
            (_, _, b) => downloads.Enqueue(b), (_, _, b) => uploads.Enqueue(b), totals.Enqueue);
        var run = SpeedTestService.ScheduleNicTestsAsync(count, 2 * count, 0, (index, _, _) => Task.Run(() =>
        {
            for (int b = 1; b <= samples; b++)
            {
                progress.Download(index, b, 1, b);
                progress.Upload(index, b, 2, 2 * b);
                progress.Total(index, 4 * b);
            }
            return new SpeedTestResult();
        }), CancellationToken.None);
        await run.WaitAsync(Timeout);
        var expected = Enumerable.Range(1, count * samples).Select(i => (long)i);
        Assert.Equal(expected, downloads);
        Assert.Equal(expected.Select(b => 2 * b), uploads);
        Assert.Equal(expected.Select(b => 4 * b), totals);
    }
}
