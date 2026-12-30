using System.Globalization;
using System.Text;
using NetSpeedTest.Converters;
using NetSpeedTest.Helpers;
using NetSpeedTest.Models;
using NetSpeedTest.Services.Web;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class QualityFormattingTests
{
    [Theory]
    [InlineData(null, "--")]
    [InlineData(double.NaN, "--")]
    [InlineData(double.PositiveInfinity, "--")]
    [InlineData(-1d, "--")]
    [InlineData(0d, "0 ms")]
    [InlineData(0.0001, "<1 ms")]
    [InlineData(0.9999, "<1 ms")]
    [InlineData(1d, "1 ms")]
    [InlineData(12.6, "13 ms")]
    public void Desktop_and_result_converter_agree_on_missing_zero_and_small_values(double? ms, string expected)
    {
        Assert.Equal(expected, FormatHelper.FormatLatency(ms));
        var converter = new LatencyDisplayConverter();
        Assert.Equal(expected, converter.Convert(ms!, typeof(string), null!, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Csv_preserves_numeric_submillisecond_values_and_zero_loss()
    {
        var row = new SpeedTestResult { LatencyMs = 0.000125, WanLatencyMs = 0.03125, PacketLoss = 0 };
        var fields = HistoryViewModel.FormatCsvRow(row).Split(',');
        Assert.Equal(14, fields.Length);
        Assert.Equal("0.000125", fields[6]);
        Assert.Equal("0.03125", fields[7]);
        Assert.Equal("0.0", fields[8]);
        Assert.Equal("0.0%", FormatHelper.FormatPacketLoss(row.PacketLoss));
    }

    [Fact]
    public void Missing_quality_is_not_a_perfect_measurement()
    {
        var fields = HistoryViewModel.FormatCsvRow(new SpeedTestResult()).Split(',');
        Assert.All(fields[6..9], value => Assert.Empty(value));
        Assert.Equal("--", FormatHelper.FormatPacketLoss(null));
    }

    [Fact]
    public void Shipped_web_uses_the_same_latency_formatter_and_escapes_history_cells()
    {
        Assert.True(StaticAssetResolver.TryResolve(null, "assets/web.js", out var bytes, out _));
        var js = Encoding.UTF8.GetString(bytes!);
        Assert.Contains("v > 0 && v < 1 ? \"<1\"", js);
        Assert.Contains("textContent = fmtLatency(s.latencyMs)", js);
        Assert.Contains("textContent = fmtLatency(s.wanLatencyMs)", js);
        Assert.Contains("textContent = fmtLatency(s.jitterMs)", js);
        Assert.Contains("fmtLatency(s.recentResult.latencyMs)", js);
        Assert.Contains("esc(fmtLatency(r.latencyMs))", js);
        Assert.Contains("esc(fmtLatency(r.jitterMs))", js);
    }
}
