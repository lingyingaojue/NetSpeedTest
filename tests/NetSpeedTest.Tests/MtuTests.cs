using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class MtuTests
{
    [Theory]
    [InlineData(1500)]
    [InlineData(1492)]
    [InlineData(1280)]
    [InlineData(68)]
    public async Task Limits_include_ipv4_and_icmp_headers(int limit)
    {
        using var client = new HttpClient();
        var packets = new List<(int Length, int Ttl, bool Df)>();
        var vm = new MoreViewModel(client)
        {
            MtuHost = "127.0.0.1",
            MtuProbe = (ip, payload, options) =>
            {
                packets.Add((payload + 28, options.Ttl, options.DontFragment));
                return Task.FromResult(payload + 28 <= limit ? IPStatus.Success : IPStatus.PacketTooBig);
            }
        };
        await vm.StartMtuCommand.ExecuteAsync(null);
        Assert.Contains($"路径 MTU = {limit} bytes", vm.MtuResult);
        Assert.Contains($"净荷 {limit - 28}", vm.MtuResult);
        Assert.InRange(packets.Count, 1, 11);
        Assert.All(packets, p =>
        {
            Assert.InRange(p.Length, 68, 1500);
            Assert.Equal(64, p.Ttl);
            Assert.True(p.Df);
        });
        Assert.False(vm.IsMtuProbing);
    }

    [Fact]
    public async Task Missing_responses_do_not_count_as_fragmentation()
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client)
        {
            MtuHost = "127.0.0.1",
            MtuProbe = (_, payload, _) => Task.FromResult(payload > 800 ? IPStatus.TimedOut : IPStatus.Success)
        };
        await vm.StartMtuCommand.ExecuteAsync(null);
        Assert.DoesNotContain("路径 MTU =", vm.MtuResult);
        Assert.Contains("超时", vm.MtuResult);
        Assert.False(vm.IsMtuProbing);
    }
}
