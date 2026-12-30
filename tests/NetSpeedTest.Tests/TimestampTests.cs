using System.Net.Http;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class TimestampTests
{
    [Theory]
    [InlineData("1700000000000", "2023-11-14 22:13:20.000", "1700000000000")]
    [InlineData("1700000000", "2023-11-14 22:13:20.000", "1700000000000")]
    [InlineData("-1", "1969-12-31 23:59:59.000", "-1000")]
    [InlineData("-1ms", "1969-12-31 23:59:59.999", "-1")]
    [InlineData("100000000000s", "5138-11-16 09:46:40.000", "100000000000000")]
    [InlineData("-1000000000000", "1938-04-24 22:13:20.000", "-1000000000000")]
    [InlineData("100000000000", "1973-03-03 09:46:40.000", "100000000000")]
    [InlineData("2023-11-14T22:13:20.123Z", "2023-11-14 22:13:20.123", "1700000000123")]
    [InlineData("2023-11-15 06:13:20.123 +08:00", "2023-11-15 06:13:20.123", "1700000000123")]
    public void Converts_both_directions_with_millisecond_precision(string input, string date, string ms)
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { TsInput = input };
        vm.ConvertTimestampCommand.Execute(null);
        Assert.Contains(date, vm.TsResult);
        Assert.Contains($"毫秒: {ms}", vm.TsResult);
        Assert.DoesNotContain("当前:", vm.TsResult);
    }

    [Fact]
    public void Prefilled_value_and_blank_both_work()
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client);
        vm.ConvertTimestampCommand.Execute(null);
        Assert.Contains($"毫秒: {vm.TsInput}", vm.TsResult);
        vm.TsInput = "  ";
        vm.ConvertTimestampCommand.Execute(null);
        Assert.Contains("当前:", vm.TsResult);
    }

    [Theory]
    [InlineData("not-a-date")]
    [InlineData("2023-02-29")]
    [InlineData("999999999999999999")]
    public void Invalid_text_is_never_reported_as_now(string input)
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { TsInput = input };
        vm.ConvertTimestampCommand.Execute(null);
        Assert.Contains("转换失败", vm.TsResult);
    }
}
