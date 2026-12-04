using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetSpeedTest.Services;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// B1-1 (F-02) 回归测试：上传请求必须校验 HTTP 状态码。
/// 旧实现写作 `using var _ = await http.SendAsync(...)`，丢弃响应导致 4xx/5xx 被当作上传成功，
/// 使失败节点贡献虚假的 Mbps。
/// </summary>
public class UploadValidationTests
{
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("netspeedtest-upload-payload");

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task SendUploadAsync_throws_on_non_success_status(int statusCode)
    {
        using var server = new TestHttpServer(statusCode);
        using var http = new HttpClient();

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            SpeedTestService.SendUploadAsync(http, server.Url, Payload, CancellationToken.None));

        Assert.Equal((HttpStatusCode)statusCode, ex.StatusCode);
        Assert.Equal(1, server.RequestCount);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(201)]
    [InlineData(204)]
    public async Task SendUploadAsync_succeeds_on_2xx(int statusCode)
    {
        using var server = new TestHttpServer(statusCode);
        using var http = new HttpClient();

        await SpeedTestService.SendUploadAsync(http, server.Url, Payload, CancellationToken.None);

        Assert.Equal(1, server.RequestCount);
    }

    [Fact]
    public async Task SendUploadAsync_posts_octet_stream_body()
    {
        using var server = new TestHttpServer(200);
        using var http = new HttpClient();

        await SpeedTestService.SendUploadAsync(http, server.Url, Payload, CancellationToken.None);

        Assert.Equal("POST", server.LastMethod);
        Assert.Equal(Payload.Length, server.LastBodyLength);
        Assert.Equal("application/octet-stream", server.LastContentType);
    }

    [Fact]
    public async Task SendUploadAsync_propagates_cancellation()
    {
        using var server = new TestHttpServer(200);
        using var http = new HttpClient();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SpeedTestService.SendUploadAsync(http, server.Url, Payload, cts.Token));
    }
}
