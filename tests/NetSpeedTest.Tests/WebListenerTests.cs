using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NetSpeedTest.Models;
using NetSpeedTest.Models.Web;
using NetSpeedTest.Services;
using NetSpeedTest.Storage;
using Xunit;

namespace NetSpeedTest.Tests;

public sealed class WebListenerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Loopback_serves_the_console_and_api_after_port_conflicts_and_restart(bool forceKestrel)
    {
        using var ctx = new WebApiTestContext();
        using var monitor = new NetworkMonitorService(new NetworkInfoService());
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        var busy = ((IPEndPoint)occupied.LocalEndpoint).Port;
        var store = new WebSettingsStore(ctx.Paths);
        Assert.True(store.Save(new WebSettings
        {
            Enabled = true,
            AllowLanAccess = false,
            PortMode = WebServerPortMode.Auto,
            LastActualPort = busy
        }));
        ctx.Host.Status = new WebStatusSnapshot { Preparing = true, CurrentProfile = "回环" };
        var service = new WebServerService(ctx.Host, ctx.Profiles, ctx.Data, ctx.Options, monitor, store, ctx.Store)
        {
            UseKestrel = forceKestrel
        };
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(8) };
        try
        {
            service.ApplySavedState();
            Assert.True(service.Enabled, service.LastError);
            Assert.False(service.LanReady);
            Assert.NotEqual(busy, service.CurrentPort);
            Assert.Equal(service.CurrentPort, store.Load().LastActualPort);
            var url = $"http://127.0.0.1:{service.CurrentPort}";
            using var home = await client.GetAsync(url);
            home.EnsureSuccessStatusCode();
            Assert.Contains("nosniff", home.Headers.GetValues("X-Content-Type-Options"));
            Assert.Contains("DENY", home.Headers.GetValues("X-Frame-Options"));
            Assert.Contains("no-referrer", home.Headers.GetValues("Referrer-Policy"));
            Assert.Contains(WebServerService.SessionToken, await home.Content.ReadAsStringAsync());
            using var status = await client.GetAsync(url + "/api/status");
            status.EnsureSuccessStatusCode();
            Assert.Equal("1", Assert.Single(status.Headers.GetValues("X-NST-Preparing")));
            using var body = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
            Assert.Equal(25, body.RootElement.EnumerateObject().Count());
            Assert.Equal("回环", body.RootElement.GetProperty("currentProfile").GetString());

            using var edit = await client.PostAsync(url + "/api/settings",
                new StringContent("""{"threadCount":13}""", Encoding.UTF8, "application/json"));
            edit.EnsureSuccessStatusCode();
            Assert.Equal(13, ctx.Options.ThreadCount);
            using var invalid = await client.PostAsync(url + "/api/settings", new StringContent(new string('x', 262145)));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            using var history = JsonDocument.Parse(await client.GetStringAsync(url + "/api/history?page=2&pageSize=3"));
            Assert.Equal(2, history.RootElement.GetProperty("page").GetInt32());
            Assert.Equal(3, history.RootElement.GetProperty("pageSize").GetInt32());
            using var missing = await client.GetAsync(url + "/assets/does-not-exist.css");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            var previous = service.CurrentPort;
            Assert.Throws<InvalidOperationException>(() => service.SetPortMode(WebServerPortMode.Custom, busy));
            Assert.True(service.Enabled, service.LastError);
            Assert.Equal(previous, service.CurrentPort);
            Assert.Equal(WebServerPortMode.Auto, store.Load().PortMode);
            occupied.Stop();
            service.SetPortMode(WebServerPortMode.Custom, busy);
            Assert.Equal(busy, service.CurrentPort);
            service.Stop();
            Assert.False(service.Enabled);
            service.Start();
            service.Start();
            Assert.True(service.Enabled, service.LastError);
            Assert.Equal(busy, service.CurrentPort);
            using var server = JsonDocument.Parse(await client.GetStringAsync($"http://127.0.0.1:{busy}/api/server"));
            Assert.Equal(busy, server.RootElement.GetProperty("port").GetInt32());
            Assert.False(server.RootElement.GetProperty("lanAccess").GetBoolean());
        }
        finally
        {
            service.Stop();
        }
    }
}
