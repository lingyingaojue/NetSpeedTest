using System.Net.Http;
using System.Net.NetworkInformation;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class DnsComparisonTests
{
    [Fact]
    public async Task Comparison_shows_only_fixed_resolver_latencies_and_keeps_failures_separate()
    {
        using var client = new HttpClient();
        var servers = new List<string>();
        var vm = new MoreViewModel(client)
        {
            DnsLatencyProbe = server =>
            {
                servers.Add(server);
                return server switch
                {
                    "8.8.8.8" => Task.FromResult((IPStatus.Success, 0L)),
                    "114.114.114.114" => Task.FromResult((IPStatus.TimedOut, 0L)),
                    "1.1.1.1" => throw new PingException("unavailable"),
                    _ => Task.FromResult((IPStatus.Success, 12L))
                };
            }
        };

        await vm.StartDnsCompCommand.ExecuteAsync(null);
        Assert.False(vm.IsDnsComparing);
        Assert.Equal(new[] { "8.8.8.8", "114.114.114.114", "1.1.1.1", "223.5.5.5" }, servers);
        var lines = vm.DnsCompResult.Split(Environment.NewLine);
        Assert.Contains("<1 ms", lines[2]);
        Assert.Contains("TimedOut", lines[3]);
        Assert.DoesNotContain("ms", lines[3]);
        Assert.Contains("unavailable", lines[4]);
        Assert.Contains("12 ms", lines[5]);
        Assert.DoesNotContain("github.com", vm.DnsCompResult);
    }
}
