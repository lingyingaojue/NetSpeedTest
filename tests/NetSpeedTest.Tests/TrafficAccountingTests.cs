using System.Net;
using System.Net.Http;
using NetSpeedTest.Models;
using NetSpeedTest.Services;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class TrafficAccountingTests
{
    private const string Url = "https://speed.example/test";
    private const int Payload = 65536 + 17;

    private sealed class Counters : NetworkInfoService
    {
        public int Reads;
        public volatile bool Drained;
        public override (long Received, long Sent)? GetCurrentBytes(string adapterId)
        {
            Interlocked.Increment(ref Reads);
            return Drained ? (1000 + 80000, 2000 + 70000) : (1000, 2000);
        }
    }

    // 每个方向只成功一次，之后等待测速预算耗尽。所有请求都在内存里完成。
    private sealed class OneResponse : HttpMessageHandler
    {
        private int _gets, _posts;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var download = request.Method == HttpMethod.Get;
            var count = download ? Interlocked.Increment(ref _gets) : Interlocked.Increment(ref _posts);
            if (count > 1) await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[download ? Payload : 0])
            };
        }
    }

    [Theory]
    [InlineData(TestMode.Download)]
    [InlineData(TestMode.Upload)]
    [InlineData(TestMode.Full)]
    public async Task Final_sample_after_workers_exit_separates_payload_from_adapter_traffic(TestMode mode)
    {
        using var client = new HttpClient(new OneResponse());
        var counters = new Counters();
        var service = new SpeedTestService(client, counters, new SpeedTestOptions
        {
            AdaptiveThreadsEnabled = false, ThreadRampUpMs = 0, TestTimeoutSec = 1,
            NicPollIntervalMs = 60000, AverageDelaySec = 0
        });
        long downloaded = -1, uploaded = -1, total = -1;
        var result = await service.RunFullTestAsync(mode == TestMode.Upload ? [] : [Url],
            mode == TestMode.Download ? [] : [Url], 2, [new() { Id = "offline" }], "test",
            onActiveThreadCount: n => { if (n == 0) counters.Drained = true; },
            onDownloadProgress: (_, _, b) => downloaded = b, onUploadProgress: (_, _, b) => uploaded = b,
            onTotalBytes: b => total = b, client: client).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, counters.Reads);
        Assert.Equal(mode == TestMode.Upload ? 0 : Payload, downloaded);
        Assert.Equal(70000, uploaded);
        Assert.Equal(150000, total);
        Assert.Equal(downloaded, result.BytesDownloaded);
        Assert.Equal(uploaded, result.BytesUploaded);
        Assert.Equal(total, result.TotalBytes);
        var duration = Assert.IsType<double>(result.DurationSeconds);
        Assert.Equal(80000 * 8 / 1e6 / duration, Assert.IsType<double>(result.DownloadMbps), 6);
        Assert.Equal(70000 * 8 / 1e6 / duration, Assert.IsType<double>(result.UploadMbps), 6);
    }

    [Fact]
    public async Task Precancelled_download_does_not_sample_or_start_workers()
    {
        using var client = new HttpClient(new OneResponse());
        var counters = new Counters();
        var service = new SpeedTestService(client, counters, new SpeedTestOptions());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RunMultiUrlTestAsync(
            [Url], 2, [new() { Id = "offline" }], "test", ct: new CancellationToken(true), client: client));
        Assert.Equal(0, counters.Reads);
    }
}
