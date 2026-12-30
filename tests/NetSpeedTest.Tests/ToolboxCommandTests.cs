using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using NetSpeedTest.Tests.Support;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class ToolboxCommandTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(8);

    [Fact]
    public async Task Http_and_headers_report_loopback_status_without_requesting_a_body()
    {
        using var server = new TestHttpServer([(404, null), (404, null)]);
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var vm = new MoreViewModel(client) { HttpUrl = server.Url, HeaderUrl = server.Url };
        await vm.StartHttpCommand.ExecuteAsync(null).WaitAsync(Deadline);
        Assert.Equal("HEAD", server.LastMethod);
        Assert.Contains("404", vm.HttpResult);
        Assert.Contains("响应时间", vm.HttpResult);
        Assert.False(vm.IsHttpTesting);
        await vm.CheckHeadersCommand.ExecuteAsync(null).WaitAsync(Deadline);
        Assert.Equal(2, server.RequestCount);
        Assert.Equal("HEAD", server.LastMethod);
        Assert.Contains("404", vm.HeaderResult);
        Assert.Contains("Content-Length", vm.HeaderResult);
        Assert.False(vm.IsHeaderChecking);
    }

    private sealed class IntermittentHandler : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (++Calls <= 2) throw new OperationCanceledException("deadline elapsed");
            var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("test") };
            reply.Headers.Add("X-Example", ["first", "second"]);
            return Task.FromResult(reply);
        }
    }

    [Fact]
    public async Task Http_and_headers_recover_from_timeout_and_display_all_header_values()
    {
        using var client = new HttpClient(new IntermittentHandler());
        var vm = new MoreViewModel(client) { HttpUrl = "https://example.test", HeaderUrl = "https://example.test" };
        await vm.StartHttpCommand.ExecuteAsync(null);
        await vm.CheckHeadersCommand.ExecuteAsync(null);
        Assert.Contains("超时", vm.HttpResult);
        Assert.Contains("超时", vm.HeaderResult);
        Assert.False(vm.IsHttpTesting);
        Assert.False(vm.IsHeaderChecking);
        await vm.StartHttpCommand.ExecuteAsync(null);
        await vm.CheckHeadersCommand.ExecuteAsync(null);
        Assert.Contains("200", vm.HttpResult);
        Assert.Contains("X-Example: first", vm.HeaderResult);
        Assert.Contains("X-Example: second", vm.HeaderResult);
        Assert.Contains("Content-Type: text/plain", vm.HeaderResult);
    }

    [Fact]
    public async Task Http_tools_reject_invalid_urls_before_sending()
    {
        var handler = new IntermittentHandler();
        using var client = new HttpClient(handler);
        var vm = new MoreViewModel(client) { HttpUrl = "file:///a", HeaderUrl = "not a URL" };
        await vm.StartHttpCommand.ExecuteAsync(null);
        await vm.CheckHeadersCommand.ExecuteAsync(null);
        Assert.Equal(0, handler.Calls);
        Assert.Contains("HTTP", vm.HttpResult);
        Assert.Contains("HTTP", vm.HeaderResult);
        Assert.False(vm.IsHttpTesting);
        Assert.False(vm.IsHeaderChecking);
    }

    [Fact]
    public async Task Ping_and_port_validate_missing_targets_before_work()
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { PingHost = "  ", PingCount = 1, PortHost = "" };
        await vm.StartPingCommand.ExecuteAsync(null).WaitAsync(Deadline);
        await vm.StartPortCommand.ExecuteAsync(null).WaitAsync(Deadline);
        Assert.Contains("请输入", vm.PingResult);
        Assert.Contains("请输入", vm.PortResult);
        Assert.False(vm.IsPinging);
        Assert.False(vm.IsPortTesting);
    }

    [Fact]
    public async Task Port_rejects_out_of_range_input_then_connects_to_a_local_listener()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { PortHost = "127.0.0.1" };
        foreach (var port in new[] { "0", "-1", "65536", "abc" })
        {
            vm.Port = port;
            await vm.StartPortCommand.ExecuteAsync(null);
            Assert.Contains("无效", vm.PortResult);
            Assert.False(vm.IsPortTesting);
        }
        vm.Port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
        await vm.StartPortCommand.ExecuteAsync(null).WaitAsync(Deadline);
        Assert.Contains("端口开放", vm.PortResult);
        Assert.False(vm.IsPortTesting);
        using var peer = await listener.AcceptTcpClientAsync().WaitAsync(Deadline);
    }

    [Fact]
    public async Task Ping_uses_at_least_one_sample_and_handles_missing_ttl()
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client)
        {
            PingHost = " 127.0.0.1 ", PingCount = 0,
            PingProbe = host => Task.FromResult((IPStatus.Success, (IPAddress?)IPAddress.Parse(host), 0L, (int?)null))
        };
        await vm.StartPingCommand.ExecuteAsync(null).WaitAsync(Deadline);
        Assert.Contains("已发送=1 已接收=1", vm.PingResult);
        Assert.Contains("0% 丢包", vm.PingResult);
        Assert.Contains("时间=<1 ms", vm.PingResult);
        Assert.DoesNotContain("TTL=", vm.PingResult);
        Assert.False(vm.IsPinging);
    }

    [Fact]
    public async Task Ping_timeout_counts_as_a_loss_while_a_send_failure_does_not()
    {
        using var client = new HttpClient();
        var calls = 0;
        var vm = new MoreViewModel(client)
        {
            PingHost = "localhost", PingCount = 1,
            PingProbe = _ => ++calls == 1 ? throw new PingException("send failed")
                : Task.FromResult((IPStatus.TimedOut, (IPAddress?)null, 0L, (int?)null))
        };
        await vm.StartPingCommand.ExecuteAsync(null);
        Assert.Contains("无有效发送", vm.PingResult);
        Assert.False(vm.IsPinging);
        await vm.StartPingCommand.ExecuteAsync(null);
        Assert.Contains("100% 丢包", vm.PingResult);
        Assert.False(vm.IsPinging);
    }

    [Fact]
    public async Task Invalid_custom_nat_server_returns_to_idle_with_a_report()
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { CustomStunServer = "example.test:70000" };
        await vm.DetectNatCommand.ExecuteAsync(null).WaitAsync(Deadline);
        Assert.Contains("格式无效", vm.NatResult);
        Assert.Contains("综合结论", vm.NatResult);
        Assert.False(vm.IsNatDetecting);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("网络测速 🌐")]
    public void Hash_uses_utf8_and_replaces_stale_output_when_cleared(string input)
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { HashInput = input };
        vm.CalcHashCommand.Execute(null);
        var bytes = Encoding.UTF8.GetBytes(input);
        foreach (var digest in new[] { MD5.HashData(bytes), SHA1.HashData(bytes), SHA256.HashData(bytes) })
            Assert.Contains(Convert.ToHexString(digest).ToLowerInvariant(), vm.HashResult);
        vm.HashInput = "";
        vm.CalcHashCommand.Execute(null);
        Assert.Equal("请输入文本", vm.HashResult);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(3, 3)]
    [InlineData(51, 50)]
    public void Uuid_generates_distinct_identifiers_within_bounds(int requested, int count)
    {
        using var client = new HttpClient();
        var vm = new MoreViewModel(client) { UuidCount = requested };
        vm.GenUuidCommand.Execute(null);
        var ids = vm.UuidResult.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
        Assert.Equal(count, ids.Length);
        Assert.Equal(count, ids.Distinct().Count());
        Assert.All(ids, id => Assert.True(Guid.TryParseExact(id, "D", out _)));
    }
}
