using System.Collections.ObjectModel;
using LiveChartsCore.Defaults;
using NetSpeedTest.Models;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class MeasurementSummaryTests
{
    [Theory]
    [InlineData(TestMode.Download, 8d, null)]
    [InlineData(TestMode.Upload, null, 2d)]
    [InlineData(TestMode.Full, 8d, 2d)]
    public void Live_adapter_row_and_chart_share_the_same_directional_sample(TestMode mode, double? dl, double? ul)
    {
        var item = new AdapterRateItem();
        ObservableCollection<ObservablePoint> downloads = [], uploads = [];
        MainViewModel.ApplyNicProgress(mode, TestMode.Download, item, downloads, 1.5, 8);
        MainViewModel.ApplyNicProgress(mode, TestMode.Upload, item, uploads, 1.5, 2);
        Assert.Equal(dl, item.DownloadMbps);
        Assert.Equal(ul, item.UploadMbps);
        Assert.Equal(dl, downloads.SingleOrDefault()?.Y);
        Assert.Equal(ul, uploads.SingleOrDefault()?.Y);
    }

    [Fact]
    public void Background_traffic_on_failed_adapters_does_not_become_the_only_valid_adapters_peak()
    {
        var failure = new SpeedTestResult { ErrorMessage = "rejected" };
        Assert.Equal(0, MeasurementSummary.CreateBatch([failure], TestMode.Full, 80).PeakMbps);
        var measured = new SpeedTestResult { DownloadMbps = 7, PeakMbps = 9 };
        Assert.Equal(9, MeasurementSummary.CreateBatch([failure, measured], TestMode.Full, 80).PeakMbps);
        var second = new SpeedTestResult { UploadMbps = 3, PeakMbps = 5 };
        Assert.Equal(11, MeasurementSummary.CreateBatch([measured, second], TestMode.Full, 11).PeakMbps);
    }

    [Fact]
    public void Batch_keeps_real_adapter_totals_and_does_not_copy_combined_rates_into_rows()
    {
        var a = new SpeedTestResult
        {
            DownloadMbps = 12, UploadMbps = 2, BytesDownloaded = 10, BytesUploaded = 5, TotalBytes = 24,
            PacketLoss = 0, UrlDetails = [new() { Url = "https://a.example" }]
        };
        var b = new SpeedTestResult { DownloadMbps = 20, TotalBytes = 40, PacketLoss = 20 };
        var failed = new SpeedTestResult { DownloadMbps = 200, UploadMbps = 35, TotalBytes = 5, ErrorMessage = "offline" };
        var batch = MeasurementSummary.CreateBatch([a, b, failed], TestMode.Full);
        Assert.Equal(14, a.AverageTotalMbps);
        Assert.Equal(20, b.AverageTotalMbps);
        Assert.Null(b.UploadMbps);
        Assert.Null(failed.DownloadMbps);
        Assert.Equal(34, batch.AverageTotalMbps);
        Assert.Equal(24, a.TotalBytes);
        Assert.Equal(69, batch.TotalBytes);
        Assert.Equal(0d, a.PacketLoss);
        Assert.Equal(20d, b.PacketLoss);
        Assert.Null(failed.PacketLoss);
        Assert.Null(batch.ErrorMessage);
        Assert.NotNull(batch.BatchId);
        Assert.Equal(batch.BatchId, b.BatchId);
        Assert.Equal(batch.BatchId, failed.BatchId);
        Assert.True(MeasurementSummary.MissingDirection(b, TestMode.Full));
        Assert.Single(batch.UrlDetails);
    }

    [Fact]
    public void No_valid_adapter_is_not_a_successful_zero_speed_measurement()
    {
        var result = MeasurementSummary.CreateBatch([new() { ErrorMessage = "no link" }], TestMode.Full);
        Assert.NotNull(result.ErrorMessage);
        Assert.Null(result.DownloadMbps);
        Assert.Null(result.UploadMbps);
        Assert.Null(result.AverageTotalMbps);
        var upload = MeasurementSummary.CreateBatch([new() { DownloadMbps = 5, UploadMbps = 0 }], TestMode.Upload);
        Assert.Null(upload.DownloadMbps);
        Assert.Equal(0d, upload.UploadMbps);
        Assert.Equal(0d, upload.AverageTotalMbps);
        Assert.False(MeasurementSummary.MissingDirection(upload, TestMode.Upload));
    }

    [Fact]
    public void Packet_loss_weights_actual_sent_counts_and_distinguishes_no_data_from_zero()
    {
        var counter = new PacketLossCounter();
        var invalid = new PacketLossSample();
        Assert.False(invalid.IsValid);
        Assert.Null(invalid.Percent);
        counter.Add(invalid);
        counter.Add(new PacketLossSample { Sent = 2, Received = 3 });
        Assert.Null(counter.Snapshot.Percent);
        counter.Add(new PacketLossSample { Sent = 15, Received = 15 });
        Assert.Equal(0d, counter.Snapshot.Percent);
        counter.Add(new PacketLossSample { Sent = 5, Received = 0 });
        Assert.Equal(25d, counter.Snapshot.Percent);
        Assert.Equal(20, counter.Snapshot.Sent);
        Assert.Equal(15, counter.Snapshot.Received);
        Assert.Equal("--", new AdapterRateItem().PacketLossDisplay);
        Assert.Equal($"{0d:F1}%", new AdapterRateItem { PacketLossPercent = 0 }.PacketLossDisplay);
    }

    [Fact]
    public void Simultaneous_adapter_callbacks_do_not_drop_samples()
    {
        var counter = new PacketLossCounter();
        Parallel.For(0, 1000, _ => counter.Add(new PacketLossSample { Sent = 5, Received = 4 }));
        var totals = counter.Snapshot;
        Assert.Equal(5000, totals.Sent);
        Assert.Equal(4000, totals.Received);
        Assert.Equal(20d, totals.Percent);
    }
}
