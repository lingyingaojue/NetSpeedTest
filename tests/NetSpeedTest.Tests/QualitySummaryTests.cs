using NetSpeedTest.Models;
using NetSpeedTest.Services.Net;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class QualitySummaryTests
{
    [Fact]
    public void Short_tests_use_each_metrics_own_samples_and_queued_ui_updates_are_not_required()
    {
        var card = new QualitySummary(0, 10);
        card.Record(QualityMetric.Lan, 0.2, 1);
        card.Record(QualityMetric.Lan, 0.6, 2);
        card.Record(QualityMetric.Wan, 90, 1);
        card.Record(QualityMetric.Wan, 8, 10);
        card.Record(QualityMetric.JitterRtt, 5, 2);
        Assert.Null(card.Live.Jitter);
        card.Record(QualityMetric.JitterRtt, 7, 3);
        card.Record(QualityMetric.JitterRtt, 3, 4);
        Assert.Equal(new QualitySnapshot(.6, 8, 3), card.Live);
        card.Invalidate(QualitySignal.LanUnavailable);
        card.Invalidate(QualitySignal.WanUnavailable);
        card.Invalidate(QualitySignal.JitterUnavailable);
        Assert.Equal(default, card.Live);
        var result = new SpeedTestResult();
        QualitySummary.ApplyFinal(new Dictionary<string, QualitySummary> { ["nic"] = card }, new(), result);
        Assert.Equal(.4, result.LatencyMs);
        Assert.Equal(8, result.WanLatencyMs);
        Assert.Equal(3, result.JitterMs);
        Assert.Null(result.PacketLoss);
    }

    [Fact]
    public void Staggered_cards_never_mix_rtts_or_average_loss_percentages()
    {
        var a = new QualitySummary(0, 5);
        var b = new QualitySummary(20, 5);
        var cards = new Dictionary<string, QualitySummary> { ["a"] = a, ["b"] = b };
        a.Record(QualityMetric.Lan, 1, 5);
        a.Record(QualityMetric.Wan, 10, 6);
        a.Record(QualityMetric.Wan, 20, 7);
        b.Record(QualityMetric.Wan, 1000, 21);
        b.Record(QualityMetric.Wan, 55, 25);
        a.Record(QualityMetric.JitterRtt, 3, 6);
        a.Record(QualityMetric.JitterRtt, 3, 7);
        b.Record(QualityMetric.JitterRtt, 1, 24);
        b.Record(QualityMetric.JitterRtt, 100, 25);
        b.Record(QualityMetric.JitterRtt, 105, 26);
        var loss = new PacketLossCounter();
        foreach (var (card, sample) in new[] { (a, new PacketLossSample { Sent = 1, Received = 1 }),
            (b, new PacketLossSample { Sent = 4, Received = 3 }) })
        {
            card.Loss.Add(sample);
            loss.Add(sample);
        }
        SpeedTestResult[] rows = [new() { NetworkAdapterId = "b" }, new() { NetworkAdapterId = "a" }];
        var aggregate = new SpeedTestResult();
        QualitySummary.ApplyFinal(cards, loss, aggregate, rows);
        Assert.Equal(55, rows[0].WanLatencyMs);
        Assert.Null(rows[0].LatencyMs);
        Assert.Equal(25, rows[0].PacketLoss);
        Assert.Equal(0, rows[1].PacketLoss);
        Assert.Equal(0, rows[1].JitterMs);
        Assert.Equal(1, aggregate.LatencyMs);
        Assert.Equal(35, aggregate.WanLatencyMs);
        Assert.Equal(5, aggregate.JitterMs);
        Assert.Equal(20, aggregate.PacketLoss);
        var cancelled = new SpeedTestResult();
        QualitySummary.ApplyFinal(cards, loss, cancelled);
        Assert.Equal(aggregate.WanLatencyMs, cancelled.WanLatencyMs);
        Assert.Equal(aggregate.JitterMs, cancelled.JitterMs);
        Assert.Equal(aggregate.PacketLoss, cancelled.PacketLoss);
    }

    [Fact]
    public void A_failed_transfer_does_not_erase_independent_quality_samples()
    {
        var card = new QualitySummary(0, 0);
        card.Record(QualityMetric.Wan, 12, 1);
        SpeedTestResult[] rows = [new() { NetworkAdapterId = "tested", ErrorMessage = "HTTP 503" },
            new() { NetworkAdapterId = "missing", ErrorMessage = "No source address" }];
        var result = new SpeedTestResult();
        QualitySummary.ApplyFinal(new Dictionary<string, QualitySummary> { ["tested"] = card }, new(), result, rows);
        Assert.Equal(12, rows[0].WanLatencyMs);
        Assert.Null(rows[1].WanLatencyMs);
        Assert.Equal(12, result.WanLatencyMs);
        Assert.Null(result.LatencyMs);
    }

    [Fact]
    public void Protocol_change_starts_a_new_window_and_final_mean_keeps_older_differences()
    {
        var card = new QualitySummary(0, 0);
        card.Record(QualityMetric.JitterRtt, 10, 0);
        card.Record(QualityMetric.JitterRtt, 60, 1);
        card.Invalidate(QualitySignal.JitterUnavailable);
        card.Record(QualityMetric.JitterRtt, 1000, 2);
        Assert.Null(card.Live.Jitter);
        for (var i = 1; i <= 49; i++) card.Record(QualityMetric.JitterRtt, 1000, i + 2);
        Assert.Equal(0, card.Live.Jitter);
        Assert.Equal(1, card.Final.Jitter);
        card.Record(QualityMetric.JitterRtt, 1049, 52);
        Assert.Equal(1, card.Live.Jitter);
        Assert.Equal(99d / 51, card.Final.Jitter);
    }

    [Fact]
    public void No_usable_samples_means_missing_not_zero()
    {
        var card = new QualitySummary(0, 0);
        foreach (var invalid in new[] { 0, -1, double.PositiveInfinity, double.NaN })
            foreach (var metric in Enum.GetValues<QualityMetric>()) card.Record(metric, invalid, 0);
        Assert.Equal(default, card.Final);
        Assert.Equal(default, QualitySnapshot.Combine([]));
    }
}
