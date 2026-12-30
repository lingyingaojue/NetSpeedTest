using System.Net;
using System.Net.Http;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class DnsLookupTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_lookup_does_not_list_the_computers_own_addresses(string host)
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { DnsHost = host };
        await vm.StartDnsCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Contains("请输入", vm.DnsResult);
        Assert.DoesNotContain("结果", vm.DnsResult);
        Assert.False(vm.IsResolving);
    }

    [Fact]
    public async Task Literal_loopback_lookup_trims_input_before_resolving()
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { DnsHost = " 127.0.0.1 " };
        await vm.StartDnsCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Contains("127.0.0.1 (InterNetwork)", vm.DnsResult);
        Assert.False(vm.IsResolving);
    }

    [Fact]
    public async Task Timeout_and_empty_reply_do_not_prevent_a_followup_lookup()
    {
        using var client = new HttpClient();
        int calls = 0;
        var vm = new MoreViewModel(client)
        {
            DnsHost = "example.test",
            DnsLookup = (_, token) =>
            {
                Assert.True(token.CanBeCanceled);
                return ++calls switch
                {
                    1 => throw new OperationCanceledException(),
                    2 => Task.FromResult(Array.Empty<IPAddress>()),
                    _ => Task.FromResult(new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
                };
            }
        };
        await vm.StartDnsCommand.ExecuteAsync(null);
        Assert.Contains("超时", vm.DnsResult);
        Assert.False(vm.IsResolving);
        await vm.StartDnsCommand.ExecuteAsync(null);
        Assert.Contains("未返回", vm.DnsResult);
        await vm.StartDnsCommand.ExecuteAsync(null);
        Assert.Contains("结果 (2 条)", vm.DnsResult);
        Assert.Contains("::1 (InterNetworkV6)", vm.DnsResult);
        Assert.False(vm.IsResolving);
    }
}
