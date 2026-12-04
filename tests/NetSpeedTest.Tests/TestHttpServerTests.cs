using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using NetSpeedTest.Tests.Support;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// <see cref="TestHttpServer"/> 自身的行为守卫：它替代 HttpListener 承担全部回环 HTTP 用例，
/// 释放后必须真的不再监听，否则端口会泄漏、后续用例可能连到已废弃的服务器上。
/// </summary>
public class TestHttpServerTests
{
    [Fact]
    public async Task Dispose_stops_accepting_new_connections()
    {
        // using 兜底：断言失败时也不会把监听端口留到测试进程结束；Dispose 支持重复调用。
        using var server = new TestHttpServer(200);
        var url = server.Url;

        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
        {
            using var first = await http.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }
        Assert.Equal(1, server.RequestCount);

        server.Dispose();

        using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
        {
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync(url));
        }

        // 释放后不再接受连接，所以计数不会继续增长；重复 Dispose 也必须安全。
        Assert.Equal(1, server.RequestCount);
        server.Dispose();
    }
}
