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

    private sealed class BusyCounters : NetworkInfoService
    {
        private long _bytes;
        public override (long Received, long Sent)? GetCurrentBytes(string adapterId)
        {
            var next = Interlocked.Add(ref _bytes, 1_000_000);
            return (next, next);
        }
    }

    [Theory]
    [InlineData(TestMode.Download)]
    [InlineData(TestMode.Upload)]
    [InlineData(TestMode.Full)]
    public async Task Background_traffic_is_absent_from_every_live_sample_of_an_unreachable_card(TestMode mode)
    {
        using var client = new HttpClient(new OneResponse(false, false));
        var service = new SpeedTestService(client, new BusyCounters(), new SpeedTestOptions
        {
            AdaptiveThreadsEnabled = false, ThreadRampUpMs = 0, TestTimeoutSec = 1,
            NicPollIntervalMs = 100, AverageDelaySec = 0
        });
        var samples = new List<double>();
        var result = await service.RunFullTestAsync(mode == TestMode.Upload ? [] : [Url],
            mode == TestMode.Download ? [] : [Url], 2, [new() { Id = "failed" }], "test",
            onDownloadProgress: (_, rate, _) => samples.Add(rate),
            onUploadProgress: (_, rate, _) => samples.Add(rate),
            onAdapterRates: (_, down, up) => samples.Add(down + up),
            onAverageTotal: samples.Add, client: client).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.NotNull(result.ErrorMessage);
        Assert.True(result.TotalBytes > 0);
        Assert.True(samples.Count >= 4);
        Assert.All(samples, rate => Assert.Equal(0, rate));
    }

    // 每个方向只成功一次，之后等待测速预算耗尽。所有请求都在内存里完成。
    private sealed class OneResponse(bool validDownload = true, bool validUpload = true) : HttpMessageHandler
    {
        private int _gets, _posts;
        public int Waiting;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var download = request.Method == HttpMethod.Get;
            var count = download ? Interlocked.Increment(ref _gets) : Interlocked.Increment(ref _posts);
            if (count > 1)
            {
                Interlocked.Increment(ref Waiting);
                await Task.Delay(Timeout.Infinite, ct);
            }
            return new HttpResponseMessage(!download && !validUpload ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[download && validDownload ? Payload : 0])
            };
        }
    }

    [Theory]
    [InlineData(TestMode.Download)]
    [InlineData(TestMode.Upload)]
    [InlineData(TestMode.Full)]
    public async Task Cancel_captures_final_counters_after_workers_exit(TestMode mode)
    {
        using var cts = new CancellationTokenSource();
        var handler = new OneResponse();
        using var client = new HttpClient(handler);
        var counters = new Counters();
        var service = new SpeedTestService(client, counters, new SpeedTestOptions
        {
            AdaptiveThreadsEnabled = false, ThreadRampUpMs = 0, TestTimeoutSec = 5,
            NicPollIntervalMs = 100, AverageDelaySec = 0
        });
        var run = service.RunFullTestAsync(mode == TestMode.Upload ? [] : [Url],
            mode == TestMode.Download ? [] : [Url], 2, [new() { Id = "offline" }], "test",
            onActiveThreadCount: n => { if (n == 0) counters.Drained = true; },
            onTotalBytes: _ => { if (Volatile.Read(ref handler.Waiting) == 2) cts.Cancel(); },
            client: client, ct: cts.Token);
        var ex = await Assert.ThrowsAsync<SpeedTestService.MeasurementCancelledException>(
            () => run.WaitAsync(TimeSpan.FromSeconds(10)));
        var result = Assert.Single(ex.Results);
        Assert.True(result.WasCancelled);
        Assert.Equal(mode == TestMode.Upload ? 0 : Payload, result.BytesDownloaded);
        Assert.Equal(70000, result.BytesUploaded);
        Assert.Equal(150000, result.TotalBytes);
        Assert.Equal(mode != TestMode.Upload, result.DownloadMbps > 0);
        Assert.Equal(mode != TestMode.Download, result.UploadMbps > 0);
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
        double? average = null;
        var result = await service.RunFullTestAsync(mode == TestMode.Upload ? [] : [Url],
            mode == TestMode.Download ? [] : [Url], 2, [new() { Id = "offline" }], "test",
            onActiveThreadCount: n => { if (n == 0) counters.Drained = true; },
            onDownloadProgress: (_, _, b) => downloaded = b, onUploadProgress: (_, _, b) => uploaded = b,
            onAverageTotal: value => average = value,
            onTotalBytes: b => total = b, client: client).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, counters.Reads);
        Assert.Equal(mode == TestMode.Upload ? 0 : Payload, downloaded);
        Assert.Equal(70000, uploaded);
        Assert.Equal(150000, total);
        Assert.Equal(downloaded, result.BytesDownloaded);
        Assert.Equal(uploaded, result.BytesUploaded);
        Assert.Equal(total, result.TotalBytes);
        var duration = Assert.IsType<double>(result.DurationSeconds);
        if (mode == TestMode.Upload) Assert.Null(result.DownloadMbps);
        else Assert.Equal(80000 * 8 / 1e6 / duration, Assert.IsType<double>(result.DownloadMbps), 6);
        if (mode == TestMode.Download) Assert.Null(result.UploadMbps);
        else Assert.Equal(70000 * 8 / 1e6 / duration, Assert.IsType<double>(result.UploadMbps), 6);
        var expected = (result.DownloadMbps ?? 0) + (result.UploadMbps ?? 0);
        Assert.Equal(expected, Assert.IsType<double>(average), 6);
        Assert.Equal(expected, result.PeakMbps, 6);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task Empty_download_and_rejected_upload_do_not_turn_background_traffic_into_results(bool dl, bool ul)
    {
        using var client = new HttpClient(new OneResponse(dl, ul));
        var counters = new Counters();
        var service = new SpeedTestService(client, counters, new SpeedTestOptions
        {
            AdaptiveThreadsEnabled = false, ThreadRampUpMs = 0, TestTimeoutSec = 1,
            NicPollIntervalMs = 60000, AverageDelaySec = 0
        });
        double downloadRate = -1, uploadRate = -1, liveAverage = -1, adapterDownload = -1, adapterUpload = -1;
        var result = await service.RunFullTestAsync([Url], [Url], 2, [new() { Id = "test-card" }], "test",
            onDownloadProgress: (_, rate, _) => downloadRate = rate,
            onUploadProgress: (_, rate, _) => uploadRate = rate,
            onAdapterRates: (_, down, up) => (adapterDownload, adapterUpload) = (down, up),
            onAverageTotal: average => liveAverage = average,
            onActiveThreadCount: n => { if (n == 0) counters.Drained = true; }, client: client)
            .WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("test-card", result.NetworkAdapterId);
        Assert.Equal(dl, result.DownloadMbps.HasValue);
        Assert.Equal(ul, result.UploadMbps.HasValue);
        Assert.Equal(dl || ul, result.ErrorMessage == null);
        Assert.Collection(result.UrlDetails, d => Assert.Equal(!dl, d.IsFailed), u => Assert.Equal(!ul, u.IsFailed));
        // 保留网卡累计字节的独立口径，但不可将未传输有效数据的网卡计入曲线和合计均速。
        Assert.Equal(150000, result.TotalBytes);
        Assert.Equal(result.DownloadMbps ?? 0, downloadRate, 6);
        Assert.Equal(result.UploadMbps ?? 0, uploadRate, 6);
        Assert.Equal(downloadRate, adapterDownload, 6);
        Assert.Equal(uploadRate, adapterUpload, 6);
        Assert.Equal(downloadRate + uploadRate, liveAverage, 6);
        Assert.Equal((result.DownloadMbps ?? 0) + (result.UploadMbps ?? 0), result.PeakMbps, 6);
    }

    [Fact]
    public void Compensation_preserves_measured_time_and_the_actual_peak()
    {
        var state = new SpeedTestService.TrafficState { Received = 1000000, Sent = 100000 };
        state.StartAverage(2);
        var options = new SpeedTestOptions { CompensationConfirmSec = 2, CompensationThreshold = 0.6 };
        state.ObserveRate(TestMode.Download, 8, 100, 1, options);
        state.ObserveRate(TestMode.Download, 1, 100, 2, options);
        Assert.True(state.IsCompensating);
        state.ObserveRate(TestMode.Download, 4.5, 100, 1, options);
        Assert.True(state.IsCompensating);
        state.ObserveRate(TestMode.Download, 6, 100, 1, options);
        Assert.False(state.IsCompensating);
        Assert.Equal(8, state.PeakRate);
        state.Received += 2500000;
        state.Sent += 625000;
        Assert.Equal((4d, 1d), state.AverageRates(7));
    }

    [Fact]
    public void Rolling_rate_observes_the_exact_window_and_fractional_intervals()
    {
        var window = new SpeedTestService.RateWindow(2);
        Assert.Equal((8d, 4d), window.Add(2, 2, 2000000, 1000000));
        Assert.Equal((2d, 1d), window.Add(3.5, 1.5, 0, 0));
        Assert.Equal((0d, 0d), window.Add(4, .5, 0, 0));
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
