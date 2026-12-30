using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using NetSpeedTest.Services.Web;

namespace NetSpeedTest.Services;

public partial class WebServerService
{
    private IWebHost? _kestrel;

    // 测试可以在支持 HTTP.sys 的主机上独立验证备用监听器。
    internal bool UseKestrel { get; init; }

    private void StartKestrel(int port)
    {
        var lan = _allowLanAccess && _bindings.Count > 0;
        var address = lan ? IPAddress.Any : IPAddress.Loopback;
        var host = new WebHostBuilder()
            .UseSetting(WebHostDefaults.PreventHostingStartupKey, "true")
            .UseKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.RequestHeadersTimeout = RequestTimeout;
                options.Limits.MaxConcurrentConnections = 128;
                options.Listen(address, port);
            })
            .Configure(app => app.Run(HandleKestrelAsync))
            .Build();
        try
        {
            host.Start();
            _kestrel = host;
        }
        catch
        {
            host.Dispose();
            throw;
        }

        _usingWildcardListener = lan;
        _lanReady = lan;
        // Kestrel 直接绑定套接字，不写 HTTP.sys URL ACL。
        if (lan) ConfigureFirewall(port);
        else if (_allowLanAccess) _lanError = LocalizationService.Get("WebServer_NoBindings");
        Logger.Log($"Web server using Kestrel on {address}:{port}");
    }

    private void StopKestrel()
    {
        var host = _kestrel;
        _kestrel = null;
        if (host == null) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            host.StopAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (Exception ex) { Logger.Log($"Web server shutdown: {ex.Message}"); }
        finally { host.Dispose(); }
    }

    private async Task HandleKestrelAsync(HttpContext context)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(RequestTimeout);
        var ct = timeout.Token;
        try
        {
            await RequestGate.WaitAsync(ct);
            try
            {
                var connection = context.Connection;
                var remote = connection.RemoteIpAddress is { } ip ? new IPEndPoint(ip, connection.RemotePort) : null;
                var request = context.Request;
                var query = request.Query.ToDictionary(k => k.Key, k => k.Value.ToString(), StringComparer.OrdinalIgnoreCase);
                var reply = await ProcessRequestAsync(request.Method, request.Path.Value ?? "/", remote,
                    request.Headers[WebSecurity.TokenHeaderName], query, request.Body, request.ContentLength, ct);
                var response = context.Response;
                ApplyHeaders(reply, (key, value) => response.Headers[key] = value);
                response.StatusCode = reply.Status;
                response.ContentType = reply.ContentType;
                response.ContentLength = reply.Bytes.Length;
                await response.Body.WriteAsync(reply.Bytes, ct);
                await response.CompleteAsync();
                if (reply.Effect == WebApiEffect.DisableServer) DeferStop();
            }
            finally { RequestGate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { context.Abort(); }
    }
}
