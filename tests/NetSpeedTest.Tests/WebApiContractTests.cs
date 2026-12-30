using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// M2/M3 回归：网页 API 的对外契约（键集/状态码/文案）由分派层保证。
/// 键集用与线上完全相同的 camelCase 序列化逐字比较——多一个或少一个键都算回归。
/// </summary>
public class WebApiContractTests : IDisposable
{
    private readonly WebApiTestContext _ctx = new();

    public void Dispose() => _ctx.Dispose();

    [Fact]
    public async Task Preparation_does_not_publish_a_running_test_or_change_the_status_schema()
    {
        _ctx.Host.Status = new WebStatusSnapshot { Preparing = true };
        var response = await _ctx.DispatchAsync("GET", "/api/status");
        var snapshot = Assert.IsType<WebStatusSnapshot>(response.Payload);
        Assert.True(snapshot.Preparing);
        var json = WebApiTestContext.JsonOf(snapshot);
        Assert.False(json.GetProperty("running").GetBoolean());
        Assert.False(json.TryGetProperty("preparing", out _));
    }

    [Fact]
    public async Task Status_payload_has_exactly_25_keys()
    {
        _ctx.Host.Status = new WebStatusSnapshot
        {
            Running = true,
            Status = "测速中",
            ElapsedSeconds = 1.5,
            DownloadMbps = 10,
            UploadMbps = 2,
            TotalMbps = 12,
            AverageMbps = 9,
            AverageDownloadMbps = 8,
            AverageUploadMbps = 1,
            AverageTotalMbps = 9,
            LatencyMs = 5,
            WanLatencyMs = 20,
            JitterMs = 1.2,
            PacketLossPercent = 0,
            PacketLossSent = 10,
            PacketLossReceived = 10,
            TotalBytes = 1024,
            ActiveThreads = 4,
            AdapterMetrics = new[]
            {
                new WebAdapterMetric
                {
                    AdapterId = "a1", AdapterName = "eth", IpAddress = "192.168.1.2",
                    LatencyMs = 1, WanLatencyMs = 2, JitterMs = 0.1
                }
            },
            ServerPort = 8080,
            ServerUrl = "http://127.0.0.1:8080",
            SelectedAdapters = new[] { "a1" },
            CurrentProfile = "默认",
            RecentResult = new WebRecentResult { DownloadMbps = 1, UploadMbps = 2, LatencyMs = 3 }
        };

        var response = await _ctx.DispatchAsync("GET", "/api/status");
        Assert.Equal(200, response.Status);

        var element = WebApiTestContext.JsonOf(response.Payload);
        var keys = WebApiTestContext.KeysOf(element);

        Assert.Equal(new[]
        {
            "running", "status", "elapsedSeconds", "downloadMbps", "uploadMbps", "totalMbps",
            "averageMbps", "averageDownloadMbps", "averageUploadMbps", "averageTotalMbps",
            "latencyMs", "wanLatencyMs", "jitterMs", "packetLossPercent", "packetLossSent",
            "packetLossReceived", "totalBytes", "activeThreads", "adapterMetrics", "packetLossScope",
            "serverPort", "serverUrl", "selectedAdapters", "currentProfile", "recentResult"
        }.OrderBy(x => x, StringComparer.Ordinal), keys.OrderBy(x => x, StringComparer.Ordinal));

        Assert.Equal(25, keys.Count);
        Assert.Equal("global", element.GetProperty("packetLossScope").GetString());
        Assert.Equal(8080, element.GetProperty("serverPort").GetInt32());

        var metric = element.GetProperty("adapterMetrics")[0];
        Assert.Equal(6, WebApiTestContext.KeysOf(metric).Count);
        var recent = element.GetProperty("recentResult");
        Assert.Equal(3, WebApiTestContext.KeysOf(recent).Count);
    }

    [Fact]
    public async Task Status_degrades_to_4_keys_when_ui_times_out()
    {
        _ctx.Host.Status = null;

        var response = await _ctx.DispatchAsync("GET", "/api/status");
        var element = WebApiTestContext.JsonOf(response.Payload);

        Assert.Equal(200, response.Status);
        Assert.Equal(
            new[] { "running", "status", "adapterMetrics", "selectedAdapters" }.OrderBy(x => x, StringComparer.Ordinal),
            WebApiTestContext.KeysOf(element).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal("unavailable", element.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Adapters_have_exactly_10_keys_each()
    {
        _ctx.Host.Adapters.Add(new WebAdapterView
        {
            Id = "a1", Name = "eth", Description = "d", Ip = "192.168.1.2", Gateway = "192.168.1.1",
            Mac = "AA", Type = "以太网", Status = "已连接", LinkSpeedBps = 1000, Selected = true
        });

        var response = await _ctx.DispatchAsync("GET", "/api/adapters");
        var element = WebApiTestContext.JsonOf(response.Payload);

        Assert.Equal(200, response.Status);
        var item = element[0];
        Assert.Equal(
            new[] { "id", "name", "description", "ip", "gateway", "mac", "type", "status", "linkSpeedBps", "selected" }
                .OrderBy(x => x, StringComparer.Ordinal),
            WebApiTestContext.KeysOf(item).OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(10, WebApiTestContext.KeysOf(item).Count);
    }

    [Fact]
    public async Task Settings_have_exactly_19_keys()
    {
        var response = await _ctx.DispatchAsync("GET", "/api/settings");
        var keys = WebApiTestContext.KeysOf(WebApiTestContext.JsonOf(response.Payload));

        Assert.Equal(200, response.Status);
        Assert.Equal(new[]
        {
            "threadCount", "testTimeoutSec", "averageDelaySec", "rateWindowSec", "nicPollIntervalMs",
            "threadRampUpMs", "latencyPollIntervalMs", "jitterTargetHost", "jitterPollIntervalMs",
            "packetLossTargetHost", "packetLossPollIntervalMs", "compensationEnabled",
            "compensationThreshold", "compensationConfirmSec", "adaptiveThreadsEnabled",
            "includeVirtualAdapters", "theme", "language", "webServerEnabled"
        }.OrderBy(x => x, StringComparer.Ordinal), keys.OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(19, keys.Count);
    }

    [Fact]
    public async Task Server_info_has_11_keys_and_each_binding_has_7()
    {
        _ctx.Server.Enabled = true;
        _ctx.Server.LanError = "netsh 报错：用户名/域名细节";
        _ctx.Server.Bindings = new[]
        {
            new WebServerBindingView
            {
                AdapterName = "eth", Description = "d", Ip = "192.168.1.2",
                SubnetMask = "255.255.255.0", PrefixLength = 24, Subnet = "192.168.1.0/24",
                Url = "http://192.168.1.2:8080/"
            }
        };

        var response = await _ctx.DispatchAsync("GET", "/api/server");
        var element = WebApiTestContext.JsonOf(response.Payload);

        Assert.Equal(200, response.Status);
        Assert.Equal(11, WebApiTestContext.KeysOf(element).Count);
        Assert.Equal("LAN setup incomplete; see application log", element.GetProperty("lanError").GetString());

        var binding = element.GetProperty("bindings")[0];
        Assert.Equal(7, WebApiTestContext.KeysOf(binding).Count);
        Assert.Equal(1, _ctx.Server.RefreshBindingsCalls);
    }

    [Fact]
    public async Task Remote_not_in_local_subnet_is_rejected_with_403()
    {
        var response = await _ctx.DispatchAsync("GET", "/api/status", remoteAllowed: false);

        Assert.Equal(403, response.Status);
        var element = WebApiTestContext.JsonOf(response.Payload);
        Assert.Equal("Forbidden", element.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Non_loopback_write_requires_a_valid_token()
    {
        var rejected = await _ctx.DispatchAsync("POST", "/api/test/stop", loopback: false);
        Assert.Equal(403, rejected.Status);

        var wrong = await _ctx.DispatchAsync("POST", "/api/test/stop", loopback: false, token: "nope");
        Assert.Equal(403, wrong.Status);

        var accepted = await _ctx.DispatchAsync("POST", "/api/test/stop", loopback: false, token: WebServerService.SessionToken);
        Assert.Equal(200, accepted.Status);

        // 回环写操作免令牌。
        var loopback = await _ctx.DispatchAsync("POST", "/api/test/stop", loopback: true);
        Assert.Equal(200, loopback.Status);
    }

    [Fact]
    public async Task Unknown_route_returns_404_not_found()
    {
        var response = await _ctx.DispatchAsync("GET", "/api/does-not-exist");

        Assert.Equal(404, response.Status);
        Assert.Equal("Not Found", WebApiTestContext.JsonOf(response.Payload).GetProperty("error").GetString());
    }

    [Fact]
    public async Task History_delete_requires_id_or_all()
    {
        var missing = await _ctx.DispatchAsync("DELETE", "/api/history");
        Assert.Equal(400, missing.Status);
        Assert.Equal("A valid id or all=true is required",
            WebApiTestContext.JsonOf(missing.Payload).GetProperty("error").GetString());

        var cleared = await _ctx.DispatchAsync("DELETE", "/api/history",
            query: new Dictionary<string, string> { ["all"] = "true" });
        Assert.Equal(200, cleared.Status);
        Assert.True(WebApiTestContext.JsonOf(cleared.Payload).GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Settings_cross_field_violation_returns_400_and_rolls_back()
    {
        _ctx.Options.TestTimeoutSec = 60;
        _ctx.Options.AverageDelaySec = 10;

        var response = await _ctx.DispatchAsync("POST", "/api/settings",
            """{ "testTimeoutSec": 10, "averageDelaySec": 30 }""");

        Assert.Equal(400, response.Status);
        var element = WebApiTestContext.JsonOf(response.Payload);
        Assert.Equal("testTimeoutSec<averageDelaySec", element.GetProperty("rejected").GetString());
        Assert.Contains("averageDelaySec", element.GetProperty("error").GetString(), StringComparison.Ordinal);

        // 矛盾组合不得留在内存单例里，也不落盘。
        Assert.Equal(60, _ctx.Options.TestTimeoutSec);
        Assert.Equal(10, _ctx.Options.AverageDelaySec);
        Assert.False(System.IO.File.Exists(_ctx.Paths.UserSettingsPath));
    }
}
