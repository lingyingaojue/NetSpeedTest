using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using Xunit;
using Xunit.Abstractions;

namespace NetSpeedTest.Tests;

public sealed class WorkerConcurrencyTests(ITestOutputHelper output)
{
    private const string Url = "https://speed.example/test";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    // 每个请求一直占用槽位到取消，确认实际并发数，而不是只核对配置值或创建的 Task 数量。
    private sealed class BlockingHandler(int expected) : HttpMessageHandler
    {
        public readonly TaskCompletionSource Full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Active, Downloads, Uploads;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method == HttpMethod.Get) Interlocked.Increment(ref Downloads);
            else Interlocked.Increment(ref Uploads);
            if (Interlocked.Increment(ref Active) == expected) Full.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                throw new InvalidOperationException();
            }
            finally { Interlocked.Decrement(ref Active); }
        }
    }

    [Theory]
    [InlineData(TestMode.Download, 128)]
    [InlineData(TestMode.Upload, 256)]
    [InlineData(TestMode.Full, 512)]
    [InlineData(TestMode.Full, 1024)]
    [InlineData(TestMode.Full, 5)]
    public async Task Fixed_workers_publish_in_order_then_drain_on_cancellation(TestMode mode, int workers)
    {
        var handler = new BlockingHandler(workers);
        using var client = new HttpClient(handler);
        var service = new SpeedTestService(client, new NetworkInfoService(), new SpeedTestOptions
        {
            AdaptiveThreadsEnabled = false, ThreadRampUpMs = 0, TestTimeoutSec = 30
        });
        var samples = new ConcurrentQueue<int>();
        void ReportActive(int value)
        {
            // 模拟偶尔较慢的 UI 订阅者。两个回调并行时，较早的计数可能最后到达。
            if (value == 1) Thread.Sleep(15);
            samples.Enqueue(value);
        }

        using var stop = new CancellationTokenSource();
        var timer = Stopwatch.StartNew();
        var run = service.RunFullTestAsync(mode == TestMode.Upload ? [] : [Url],
            mode == TestMode.Download ? [] : [Url], workers, [new() { Id = "test" }], "test",
            onActiveThreadCount: ReportActive, ct: stop.Token, client: client);
        try
        {
            await handler.Full.Task.WaitAsync(Deadline);
            Assert.Equal(workers, Volatile.Read(ref handler.Active));
            Assert.Equal(mode == TestMode.Upload ? 0 : mode == TestMode.Download ? workers : (workers + 1) / 2, handler.Downloads);
            Assert.Equal(workers - handler.Downloads, handler.Uploads);
        }
        finally
        {
            output.WriteLine($"Active {workers}, ramp {timer.ElapsedMilliseconds} ms");
            timer.Restart();
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Deadline));
            output.WriteLine($"Cancel and drain {timer.ElapsedMilliseconds} ms");
        }

        Assert.Equal(0, handler.Active);
        Assert.Equal(Enumerable.Range(1, workers).Concat(Enumerable.Range(0, workers).Reverse()), samples);
    }
}
