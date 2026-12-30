using System.Net;
using System.Net.Http;
using NetSpeedTest.ViewModels;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class IpLookupTests
{
    private sealed class Handler(Func<Uri, string> respond) : HttpMessageHandler
    {
        internal readonly List<Uri> Calls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Calls.Add(uri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(respond(uri)) });
        }
    }

    [Theory]
    [InlineData(" 8.8.8.8 ", "8.8.8.8")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    public async Task Geo_displays_a_successful_response_and_requests_error_fields(string input, string ip)
    {
        var handler = new Handler(_ => """{"status":"success","country":"测试地区","isp":"example"}""");
        using var client = new HttpClient(handler);
        var vm = new MoreViewModel(client) { GeoIp = input };
        await vm.StartGeoCommand.ExecuteAsync(null);
        var uri = Assert.Single(handler.Calls);
        Assert.Equal("/json/" + ip, Uri.UnescapeDataString(uri.AbsolutePath));
        Assert.Contains("status", uri.Query);
        Assert.Contains("message", uri.Query);
        Assert.Contains("测试地区", vm.GeoResult);
        Assert.Contains("ISP: example", vm.GeoResult);
        Assert.False(vm.IsGeoQuerying);
    }

    [Theory]
    [InlineData("")]
    [InlineData("8.8")]
    [InlineData("256.1.2.3")]
    [InlineData("8.8.8.8/test")]
    [InlineData("host.example")]
    public async Task Geo_does_not_submit_a_blank_or_malformed_ip(string input)
    {
        var handler = new Handler(_ => "{}");
        using var client = new HttpClient(handler);
        var vm = new MoreViewModel(client) { GeoIp = input };
        await vm.StartGeoCommand.ExecuteAsync(null);
        Assert.Empty(handler.Calls);
        Assert.Contains("IP", vm.GeoResult);
        Assert.False(vm.IsGeoQuerying);
    }

    [Theory]
    [InlineData("""{"status":"fail","message":"private range"}""", "private range")]
    [InlineData("{}", "失败")]
    [InlineData("""{"status":"success"}""", "失败")]
    [InlineData("not json", "失败")]
    public async Task Geo_fails_instead_of_showing_an_empty_report_then_can_retry(string body, string expected)
    {
        var first = true;
        using var client = new HttpClient(new Handler(_ =>
            first ? body : """{"status":"success","city":"example"}"""));
        var vm = new MoreViewModel(client);
        await vm.StartGeoCommand.ExecuteAsync(null);
        Assert.Contains(expected, vm.GeoResult);
        Assert.DoesNotContain("数据来源", vm.GeoResult);
        Assert.False(vm.IsGeoQuerying);
        first = false;
        await vm.StartGeoCommand.ExecuteAsync(null);
        Assert.Contains("城市: example", vm.GeoResult);
    }

    [Fact]
    public async Task Geo_timeout_is_identified_and_releases_the_command()
    {
        using var client = new HttpClient(new Handler(_ => throw new TaskCanceledException()));
        var vm = new MoreViewModel(client);
        await vm.StartGeoCommand.ExecuteAsync(null);
        Assert.Contains("超时", vm.GeoResult);
        Assert.False(vm.IsGeoQuerying);
    }

    [Fact]
    public async Task Public_ip_handles_plain_and_localized_results_and_rejects_unexpected_content()
    {
        using var client = new HttpClient(new Handler(uri => uri.Host switch
        {
            "api.ipify.org" => "2001:db8::a\n",
            "myip.ipip.net" => "当前 IP：203.0.113.12  来自于：测试",
            _ => "<html>retry later</html>"
        }));
        var vm = new MoreViewModel(client);
        await vm.CheckPublicIpCommand.ExecuteAsync(null);
        Assert.Contains("2001:db8::a", vm.PublicIpResult);
        Assert.Contains("203.0.113.12", vm.PublicIpResult);
        Assert.Contains("ifconfig.me: 失败", vm.PublicIpResult);
        Assert.DoesNotContain("<html>", vm.PublicIpResult);
        Assert.False(vm.IsCheckingPublicIp);
    }

    [Fact]
    public async Task Public_ip_continues_after_timeout_and_rejects_empty_or_partial_results()
    {
        using var client = new HttpClient(new Handler(uri => uri.Host switch
        {
            "api.ipify.org" => throw new TaskCanceledException(),
            "myip.ipip.net" => "   ",
            _ => "1234"
        }));
        var vm = new MoreViewModel(client);
        await vm.CheckPublicIpCommand.ExecuteAsync(null);
        Assert.Contains("api.ipify.org: 超时", vm.PublicIpResult);
        Assert.Contains("myip.ipip.net: 失败", vm.PublicIpResult);
        Assert.Contains("ifconfig.me: 失败", vm.PublicIpResult);
        Assert.False(vm.IsCheckingPublicIp);
    }
}
