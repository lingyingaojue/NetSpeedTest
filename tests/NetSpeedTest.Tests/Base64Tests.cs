using System.Net.Http;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class Base64Tests
{
    [Theory]
    [InlineData("/w==")]
    [InlineData("5L0=")]
    [InlineData("%%%")]
    public void Invalid_base64_or_utf8_is_reported_without_replacement_characters(string input)
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { B64Input = input };
        vm.EncodeBase64Command.Execute(null);
        Assert.Contains("无法解码", vm.B64Result);
        Assert.DoesNotContain("\uFFFD", vm.B64Result);
    }

    [Fact]
    public void Unicode_round_trip()
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { B64Input = "你好" };
        vm.EncodeBase64Command.Execute(null);
        Assert.Contains("5L2g5aW9", vm.B64Result);
        vm.B64Input = "5L2g5aW9";
        vm.EncodeBase64Command.Execute(null);
        Assert.Contains("你好", vm.B64Result);
    }
}
