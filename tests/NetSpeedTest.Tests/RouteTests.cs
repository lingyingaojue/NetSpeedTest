using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class RouteTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(30)]
    public async Task Destination_publishes_the_complete_trace(int last)
    {
        using var client = new HttpClient();
        int calls = 0;
        var vm = new MoreViewModel(client)
        {
            TraceHost = "127.0.0.1",
            TraceProbe = (host, ttl) =>
            {
                calls++;
                return Task.FromResult((ttl == last ? IPStatus.Success : IPStatus.TtlExpired,
                    (IPAddress?)IPAddress.Loopback, 2L));
            }
        };
        await vm.StartTraceCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Contains("已到达目标", vm.TraceResult);
        Assert.Contains($"{last,2}  127.0.0.1  2ms", vm.TraceResult);
        Assert.Equal(last, calls);
        Assert.False(vm.IsTracing);
    }
}
