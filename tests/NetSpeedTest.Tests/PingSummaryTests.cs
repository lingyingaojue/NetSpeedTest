using System.Net.Http;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class PingSummaryTests
{
    [Fact]
    public async Task Invalid_host_does_not_increment_the_sent_count()
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { PingHost = "", PingCount = 1 };
        await vm.StartPingCommand.ExecuteAsync(null);
        Assert.False(vm.IsPinging);
        Assert.Contains("发送失败", vm.PingResult);
        Assert.Contains("已发送=0 已接收=0 丢包率=--", vm.PingResult);
    }

    [Fact]
    public void No_successful_send_is_not_a_loss_measurement()
    {
        var text = MoreViewModel.FormatPingSummary(0, []);
        Assert.Contains("丢包率=--", text);
        Assert.DoesNotContain("%", text);
        Assert.DoesNotContain("平均", text);
    }

    [Fact]
    public void All_sent_but_unanswered_is_total_loss()
    {
        var text = MoreViewModel.FormatPingSummary(3, []);
        Assert.Contains("已发送=3 已接收=0 丢失=3 (100% 丢包)", text);
        Assert.DoesNotContain("平均", text);
    }

    [Fact]
    public void Partial_loss_uses_actual_sent_count_and_only_averages_replies()
    {
        var text = MoreViewModel.FormatPingSummary(3, [2, 5]);
        Assert.Contains("已发送=3 已接收=2 丢失=1 (33.3% 丢包)", text);
        Assert.Contains("最短=2 ms 最长=5 ms 平均=3.5 ms", text);
    }

    [Fact]
    public void Successful_zero_millisecond_ping_is_a_received_packet()
    {
        var text = MoreViewModel.FormatPingSummary(1, [0]);
        Assert.Contains("丢失=0 (0% 丢包)", text);
        Assert.Contains("最短=<1 ms 最长=<1 ms 平均=<1 ms", text);
    }
}
