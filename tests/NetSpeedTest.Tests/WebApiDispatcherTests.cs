using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services;
using NetSpeedTest.Services.Web;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// M3 回归：分派层逐条路由的行为（状态码 + 副作用），用假 IAppHost/IWebServerControl 驱动，
/// 不需要 WPF Application、不写 %LOCALAPPDATA%。
/// </summary>
public class WebApiDispatcherTests : IDisposable
{
    private readonly WebApiTestContext _ctx = new();

    public void Dispose() => _ctx.Dispose();

    // ==================== test/start ====================

    [Fact]
    public async Task Test_start_returns_200_when_host_reports_started()
    {
        var response = await _ctx.DispatchAsync("POST", "/api/test/start",
            """{ "mode": "upload", "adapterIds": ["a1"], "urls": ["http://8.8.8.8/x"] }""");

        Assert.Equal(200, response.Status);
        Assert.True(WebApiTestContext.JsonOf(response.Payload).GetProperty("ok").GetBoolean());
        Assert.Equal(TestMode.Upload, _ctx.Host.LastStartMode);
        Assert.Equal(new[] { "a1" }, _ctx.Host.LastStartAdapterIds);
        Assert.Equal(new[] { "http://8.8.8.8/x" }, _ctx.Host.LastStartUrls);
    }

    [Fact]
    public async Task Test_start_returns_409_when_already_running()
    {
        _ctx.Host.StartOutcome = WebTestStartOutcome.AlreadyRunning;

        var response = await _ctx.DispatchAsync("POST", "/api/test/start", """{ "mode": "download" }""");

        Assert.Equal(409, response.Status);
        Assert.Equal("already testing", WebApiTestContext.JsonOf(response.Payload).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Test_start_returns_409_when_command_not_executed()
    {
        _ctx.Host.StartOutcome = WebTestStartOutcome.DidNotStart;

        var response = await _ctx.DispatchAsync("POST", "/api/test/start", """{ "mode": "full" }""");

        Assert.Equal(409, response.Status);
        var element = WebApiTestContext.JsonOf(response.Payload);
        Assert.Equal("test did not start", element.GetProperty("error").GetString());
        Assert.Equal("Command could not be executed", element.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Test_start_returns_409_when_state_never_flips()
    {
        // 命令执行了，但测速始终没进入运行态：必须 409，不能假成功。
        _ctx.Host.StartOutcome = WebTestStartOutcome.Started;
        _ctx.Host.MarkRunningOnStart = false;
        _ctx.Dispatcher.ConfirmationTimeout = TimeSpan.FromMilliseconds(300);

        var response = await _ctx.DispatchAsync("POST", "/api/test/start", """{ "mode": "download" }""");

        Assert.Equal(409, response.Status);
        Assert.Equal("The test did not enter the running state",
            WebApiTestContext.JsonOf(response.Payload).GetProperty("message").GetString());
        // 启动失败的「API 发起」标记必须复位，避免影响用户手动测速。
        Assert.Equal(1, _ctx.Host.ClearApiInitiatedCalls);
    }

    [Fact]
    public async Task Test_start_returns_503_when_ui_unavailable()
    {
        _ctx.Host.StartOutcome = WebTestStartOutcome.UiUnavailable;

        var response = await _ctx.DispatchAsync("POST", "/api/test/start", """{ "mode": "download" }""");

        Assert.Equal(503, response.Status);
        var element = WebApiTestContext.JsonOf(response.Payload);
        Assert.Equal("UI unavailable", element.GetProperty("error").GetString());
        Assert.Equal("The UI thread did not respond in time", element.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Test_start_rejects_non_public_url_with_400()
    {
        var response = await _ctx.DispatchAsync("POST", "/api/test/start",
            """{ "mode": "download", "urls": ["http://127.0.0.1/x"] }""");

        Assert.Equal(400, response.Status);
        Assert.Equal("Bad Request", WebApiTestContext.JsonOf(response.Payload).GetProperty("error").GetString());
        Assert.Null(_ctx.Host.LastStartMode); // 校验失败时命令不该被执行
    }

    // ==================== test/stop ====================

    [Fact]
    public async Task Test_stop_returns_200()
    {
        _ctx.Host.IsTesting = true;

        var response = await _ctx.DispatchAsync("POST", "/api/test/stop");

        Assert.Equal(200, response.Status);
        Assert.False(_ctx.Host.IsTesting);
    }

    [Fact]
    public async Task Test_stop_returns_503_when_ui_unavailable()
    {
        _ctx.Host.StopResult = false;

        var response = await _ctx.DispatchAsync("POST", "/api/test/stop");

        Assert.Equal(503, response.Status);
        Assert.Equal("UI unavailable", WebApiTestContext.JsonOf(response.Payload).GetProperty("error").GetString());
    }

    // ==================== adapters/select ====================

    [Fact]
    public async Task Adapter_select_returns_400_when_no_valid_id()
    {
        _ctx.Host.Adapters.Add(new WebAdapterView { Id = "a1", Name = "eth" });

        var response = await _ctx.DispatchAsync("POST", "/api/adapters/select",
            """{ "adapterIds": ["nope"] }""");

        Assert.Equal(400, response.Status);
        Assert.Empty(_ctx.Host.LastAppliedAdapterIds);
    }

    [Fact]
    public async Task Adapter_select_returns_503_when_ui_unavailable()
    {
        _ctx.Host.Adapters.Add(new WebAdapterView { Id = "a1", Name = "eth" });
        _ctx.Host.ApplySelectionResult = false;

        var response = await _ctx.DispatchAsync("POST", "/api/adapters/select",
            """{ "adapterIds": ["a1"] }""");

        Assert.Equal(503, response.Status);
        Assert.Equal("Adapter selection could not be applied",
            WebApiTestContext.JsonOf(response.Payload).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Adapter_select_filters_unknown_ids_and_returns_200()
    {
        _ctx.Host.Adapters.Add(new WebAdapterView { Id = "a1", Name = "eth" });
        _ctx.Host.Adapters.Add(new WebAdapterView { Id = "a2", Name = "wifi" });

        var response = await _ctx.DispatchAsync("POST", "/api/adapters/select",
            """{ "adapterIds": ["a1", "nope", "a1"] }""");

        Assert.Equal(200, response.Status);
        Assert.Equal(new[] { "a1" }, _ctx.Host.LastAppliedAdapterIds);
        var selected = WebApiTestContext.JsonOf(response.Payload).GetProperty("selectedAdapterIds");
        Assert.Equal(1, selected.GetArrayLength());
    }

    // ==================== settings ====================

    [Fact]
    public async Task Settings_enable_failure_returns_503()
    {
        _ctx.Server.Enabled = false;
        _ctx.Server.EnableResult = false;

        var response = await _ctx.DispatchAsync("POST", "/api/settings", """{ "webServerEnabled": true }""");

        Assert.Equal(503, response.Status);
        Assert.Equal("Web server could not be started",
            WebApiTestContext.JsonOf(response.Payload).GetProperty("message").GetString());
        Assert.Equal(1, _ctx.Server.EnableCalls);
    }

    [Fact]
    public async Task Settings_disable_requests_deferred_stop_effect()
    {
        _ctx.Server.Enabled = true;

        var response = await _ctx.DispatchAsync("POST", "/api/settings", """{ "webServerEnabled": false }""");

        Assert.Equal(200, response.Status);
        Assert.Equal(WebApiEffect.DisableServer, response.Effect);
        // 停止必须延后到响应之后，不能在分派里同步执行。
        Assert.Equal(0, _ctx.Server.DisableAfterResponseCalls);
    }

    [Fact]
    public async Task Settings_enable_persists_and_reports_enabled()
    {
        _ctx.Server.Enabled = false;

        var response = await _ctx.DispatchAsync("POST", "/api/settings", """{ "webServerEnabled": true, "threadCount": 64 }""");

        Assert.Equal(200, response.Status);
        Assert.Equal(1, _ctx.Server.EnableCalls);
        Assert.Equal(64, _ctx.Options.ThreadCount);
        Assert.True(System.IO.File.Exists(_ctx.Paths.UserSettingsPath));
    }

    [Fact]
    public async Task Settings_theme_and_language_are_applied_through_the_host()
    {
        var response = await _ctx.DispatchAsync("POST", "/api/settings",
            """{ "theme": "Light", "language": "EnUS" }""");

        Assert.Equal(200, response.Status);
        var call = Assert.Single(_ctx.Host.AppearanceCalls);
        Assert.Equal(ThemeMode.Light, call.Theme);
        Assert.Equal(LanguageMode.EnUS, call.Language);
    }

    [Fact]
    public async Task Settings_do_not_touch_appearance_when_not_requested()
    {
        var response = await _ctx.DispatchAsync("POST", "/api/settings", """{ "threadCount": 32 }""");

        Assert.Equal(200, response.Status);
        Assert.Empty(_ctx.Host.AppearanceCalls);
    }

    [Fact]
    public async Task Unexpected_exception_returns_500_without_leaking_details()
    {
        _ctx.Host.ThrowOnGetStatus = true;

        var response = await _ctx.DispatchAsync("GET", "/api/status");

        Assert.Equal(500, response.Status);
        var element = WebApiTestContext.JsonOf(response.Payload);
        Assert.Equal("Internal Server Error", element.GetProperty("error").GetString());
        Assert.Equal("The request could not be completed", element.GetProperty("message").GetString());

        // 内部异常文案/路径不得出现在响应里。
        var json = element.ToString();
        Assert.DoesNotContain("internal detail", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("InvalidOperationException", json, StringComparison.OrdinalIgnoreCase);
    }

    // ==================== profiles / history ====================

    [Fact]
    public async Task Profiles_post_rejects_non_public_url_with_400()
    {
        _ctx.Options.TestTimeoutSec = 60;

        var response = await _ctx.DispatchAsync("POST", "/api/profiles",
            """{ "name": "p", "downloadUrls": ["http://192.168.1.1/x"], "uploadUrls": [] }""");

        Assert.Equal(400, response.Status);
        Assert.DoesNotContain(_ctx.Profiles.GetAllProfiles(), p => p.Name == "p");
    }

    [Fact]
    public async Task History_get_clamps_page_and_page_size()
    {
        var response = await _ctx.DispatchAsync("GET", "/api/history",
            query: new Dictionary<string, string> { ["page"] = "0", ["pageSize"] = "9999" });

        Assert.Equal(200, response.Status);
        var element = WebApiTestContext.JsonOf(response.Payload);
        Assert.Equal(1, element.GetProperty("page").GetInt32());
        Assert.Equal(500, element.GetProperty("pageSize").GetInt32());
        Assert.Equal(0, element.GetProperty("total").GetInt32());
    }
}
