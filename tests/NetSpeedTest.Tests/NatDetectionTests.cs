using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NetSpeedTest.Services;
using Xunit;

namespace NetSpeedTest.Tests;

/// <summary>
/// STUN 协议原语回归：解析校验、Transaction ID 匹配、共享源端口与所有等待的有界性。
/// 重点用例 <see cref="QueryManyAsync_times_out_when_no_server_replies"/> 锁住本次修复——
/// 旧实现使用无超时的 UdpClient.ReceiveAsync()，服务器不回包时会永久挂起。
/// </summary>
public class StunProbeTests
{
    [Fact]
    public void TryParseBindingSuccess_decodes_xor_mapped_address()
    {
        var request = StunProbe.CreateBindingRequest();
        var expected = new IPEndPoint(IPAddress.Parse("203.0.113.42"), 51234);
        var response = StunTestPacket.BindingSuccess(request.TransactionId, expected);

        Assert.True(StunProbe.TryParseBindingSuccess(response, request.TransactionId, out var mapped));
        Assert.NotNull(mapped);
        Assert.Equal(expected.Address, mapped!.Address);
        Assert.Equal(expected.Port, mapped.Port);
    }

    [Fact]
    public void TryParseBindingSuccess_rejects_wrong_transaction_id()
    {
        var request = StunProbe.CreateBindingRequest();
        var response = StunTestPacket.BindingSuccess(
            request.TransactionId, new IPEndPoint(IPAddress.Parse("203.0.113.42"), 51234));

        Assert.False(StunProbe.TryParseBindingSuccess(response, new byte[12], out var mapped));
        Assert.Null(mapped);
    }

    [Fact]
    public void TryParseBindingSuccess_rejects_malformed_packets_without_throwing()
    {
        var request = StunProbe.CreateBindingRequest();
        var valid = StunTestPacket.BindingSuccess(
            request.TransactionId, new IPEndPoint(IPAddress.Parse("203.0.113.42"), 51234));

        Assert.False(StunProbe.TryParseBindingSuccess(valid.AsSpan(0, 10).ToArray(), request.TransactionId, out _));

        var truncated = (byte[])valid.Clone();
        truncated[3] = 0xFF; // 声明长度远大于实际数据
        Assert.False(StunProbe.TryParseBindingSuccess(truncated, request.TransactionId, out _));

        var oversizedAttribute = (byte[])valid.Clone();
        oversizedAttribute[23] = 0xFF; // 属性长度越界
        Assert.False(StunProbe.TryParseBindingSuccess(oversizedAttribute, request.TransactionId, out _));

        var wrongCookie = (byte[])valid.Clone();
        wrongCookie[4] = 0x00;
        Assert.False(StunProbe.TryParseBindingSuccess(wrongCookie, request.TransactionId, out _));
    }

    [Fact]
    public async Task QueryManyAsync_times_out_when_no_server_replies()
    {
        using var silent = new FakeStunServer(respond: false);
        using var socket = StunProbe.CreateUdpSocket(out _);
        var servers = new[] { new IPEndPoint(IPAddress.Loopback, silent.Port) };

        var stopwatch = Stopwatch.StartNew();
        var results = await StunProbe.QueryManyAsync(
            socket, servers, TimeSpan.FromMilliseconds(150), CancellationToken.None);
        stopwatch.Stop();

        Assert.Single(results);
        Assert.Equal(StunProbeStatus.Timeout, results[0].Status);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"探测耗时异常：{stopwatch.Elapsed}");
    }

    [Fact]
    public async Task QueryManyAsync_matches_out_of_order_responses_by_transaction_id()
    {
        using var slow = new FakeStunServer(
            _ => new IPEndPoint(IPAddress.Parse("203.0.113.1"), 40001), responseDelayMs: 200);
        using var fast = new FakeStunServer(
            _ => new IPEndPoint(IPAddress.Parse("203.0.113.1"), 40002));
        using var socket = StunProbe.CreateUdpSocket(out _);

        var servers = new[]
        {
            new IPEndPoint(IPAddress.Loopback, slow.Port),
            new IPEndPoint(IPAddress.Loopback, fast.Port)
        };
        var results = await StunProbe.QueryManyAsync(
            socket, servers, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.Equal(StunProbeStatus.Success, results[0].Status);
        Assert.Equal(40001, results[0].Mapped!.Port);
        Assert.Equal(StunProbeStatus.Success, results[1].Status);
        Assert.Equal(40002, results[1].Mapped!.Port);
    }

    [Fact]
    public async Task QueryManyAsync_uses_one_source_port_for_all_servers()
    {
        using var first = new FakeStunServer();
        using var second = new FakeStunServer();
        using var socket = StunProbe.CreateUdpSocket(out var localPort);

        var servers = new[]
        {
            new IPEndPoint(IPAddress.Loopback, first.Port),
            new IPEndPoint(IPAddress.Loopback, second.Port)
        };
        var results = await StunProbe.QueryManyAsync(
            socket, servers, TimeSpan.FromSeconds(2), CancellationToken.None);

        Assert.All(results, r => Assert.Equal(StunProbeStatus.Success, r.Status));
        Assert.Contains(localPort, first.SourcePorts);
        Assert.Contains(localPort, second.SourcePorts);
    }

    [Fact]
    public async Task ProbeHairpinAsync_detects_echoed_request()
    {
        using var target = new FakeStunServer();
        using var socket = StunProbe.CreateUdpSocket(out _);

        var supported = await StunProbe.ProbeHairpinAsync(
            socket,
            new IPEndPoint(IPAddress.Loopback, target.Port),
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        Assert.True(supported);
    }

    [Fact]
    public async Task ProbeHairpinAsync_times_out_without_echo()
    {
        using var silent = new FakeStunServer(respond: false);
        using var socket = StunProbe.CreateUdpSocket(out _);

        var stopwatch = Stopwatch.StartNew();
        var supported = await StunProbe.ProbeHairpinAsync(
            socket,
            new IPEndPoint(IPAddress.Loopback, silent.Port),
            TimeSpan.FromMilliseconds(150),
            CancellationToken.None);
        stopwatch.Stop();

        Assert.False(supported);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Hairpin 耗时异常：{stopwatch.Elapsed}");
    }

    [Fact]
    public async Task QueryTcpAsync_parses_framed_binding_success()
    {
        using var server = new FakeTcpStunServer();

        var mapped = await StunProbe.QueryTcpAsync(
            new IPEndPoint(IPAddress.Loopback, server.Port),
            TimeSpan.FromSeconds(2),
            CancellationToken.None);

        Assert.NotNull(mapped);
        Assert.Equal(IPAddress.Parse("203.0.113.7"), mapped!.Address);
        Assert.Equal(45678, mapped.Port);
    }

    [Fact]
    public async Task QueryTcpAsync_times_out_when_server_is_silent()
    {
        using var server = new FakeTcpStunServer(respond: false);

        var stopwatch = Stopwatch.StartNew();
        var mapped = await StunProbe.QueryTcpAsync(
            new IPEndPoint(IPAddress.Loopback, server.Port),
            TimeSpan.FromMilliseconds(200),
            CancellationToken.None);
        stopwatch.Stop();

        Assert.Null(mapped);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"TCP 探测耗时异常：{stopwatch.Elapsed}");
    }
}

/// <summary>
/// NAT 检测编排回归：静默 STUN、总超时、共享源端口下的锥形/对称判定与结论输出。
/// 所有用例均使用 loopback 假服务器与假 HTTP handler，不访问真实外网。
/// </summary>
public class NatDetectionServiceTests
{
    private static readonly IPAddress PublicIp = IPAddress.Parse("203.0.113.10");

    private static NatDetectionOptions Options(params NatServer[] servers) => new()
    {
        Servers = servers,
        DnsTimeout = TimeSpan.FromMilliseconds(200),
        StunBatchTimeout = TimeSpan.FromMilliseconds(400),
        HttpTimeout = TimeSpan.FromMilliseconds(200),
        HairpinTimeout = TimeSpan.FromMilliseconds(150),
        TcpTimeout = TimeSpan.FromMilliseconds(150),
        OverallTimeout = TimeSpan.FromSeconds(3),
        ProbeHairpin = false,
        ProbeTcp = false
    };

    private static NatServer Local(FakeStunServer server, string label) =>
        new("127.0.0.1", server.Port, label);

    [Fact]
    public async Task DetectAsync_with_silent_stun_servers_returns_unknown_conclusion()
    {
        using var silent = new FakeStunServer(respond: false);
        using var http = FakeHttp.Failing();
        var service = new NatDetectionService(http);

        var stopwatch = Stopwatch.StartNew();
        var report = await service.DetectAsync(
            Options(Local(silent, "silent")), null, CancellationToken.None);
        stopwatch.Stop();

        // CI runner 负载下异步续体可能明显延后；服务本身有 3 秒 OverallTimeout，
        // 这里的 20 秒只用于测试环境抖动，不放松产品侧的时限保证。
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"检测耗时异常：{stopwatch.Elapsed}");
        Assert.Contains("STUN 全部不可达", report);
        Assert.Contains("NAT 状态: 无法判断", report);
        Assert.Contains("综合结论", report);
    }

    [Fact]
    public async Task DetectAsync_overall_timeout_still_returns_a_conclusion()
    {
        using var silent = new FakeStunServer(respond: false);
        using var http = FakeHttp.Hanging();
        var service = new NatDetectionService(http);
        var options = Options(Local(silent, "silent")) with
        {
            StunBatchTimeout = TimeSpan.FromSeconds(5),
            HttpTimeout = TimeSpan.FromSeconds(5),
            OverallTimeout = TimeSpan.FromMilliseconds(300)
        };

        var stopwatch = Stopwatch.StartNew();
        var report = await service.DetectAsync(options, null, CancellationToken.None);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"总超时未生效：{stopwatch.Elapsed}");
        Assert.Contains("检测超时", report);
        Assert.Contains("综合结论", report);
    }

    [Fact]
    public async Task DetectAsync_overall_timeout_during_hairpin_still_returns_a_conclusion()
    {
        using var silent = new FakeStunServer(respond: false);
        using var server = new FakeStunServer(
            _ => new IPEndPoint(IPAddress.Loopback, silent.Port));
        using var http = FakeHttp.Failing();
        var service = new NatDetectionService(http);
        var options = Options(Local(server, "A")) with
        {
            ProbeHairpin = true,
            HairpinTimeout = TimeSpan.FromSeconds(5),
            OverallTimeout = TimeSpan.FromMilliseconds(600)
        };

        var stopwatch = Stopwatch.StartNew();
        var report = await service.DetectAsync(options, null, CancellationToken.None);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"总超时未生效：{stopwatch.Elapsed}");
        Assert.True(report.Contains("检测超时"), report);
        Assert.Contains("综合结论", report);
    }

    [Fact]
    public async Task DetectAsync_two_servers_same_mapped_port_reports_cone()
    {
        using var first = new FakeStunServer(source => new IPEndPoint(PublicIp, source.Port));
        using var second = new FakeStunServer(source => new IPEndPoint(PublicIp, source.Port));
        using var http = FakeHttp.Ok(PublicIp.ToString());
        var service = new NatDetectionService(http);

        var report = await service.DetectAsync(
            Options(Local(first, "A"), Local(second, "B")), null, CancellationToken.None);

        Assert.Contains("映射端口数: 1", report);
        Assert.Contains("映射行为: 锥形", report);
        Assert.Contains("端口保留: ✓", report);
        Assert.Contains("✓ 两方一致", report);
    }

    [Fact]
    public async Task DetectAsync_two_servers_different_mapped_ports_reports_symmetric()
    {
        using var first = new FakeStunServer(source => new IPEndPoint(PublicIp, source.Port));
        using var second = new FakeStunServer(source =>
            new IPEndPoint(PublicIp, source.Port == 65535 ? 60000 : source.Port + 1));
        using var http = FakeHttp.Ok(PublicIp.ToString());
        var service = new NatDetectionService(http);

        var report = await service.DetectAsync(
            Options(Local(first, "A"), Local(second, "B")), null, CancellationToken.None);

        Assert.Contains("映射端口数: 2", report);
        Assert.Contains("映射行为: 对称型", report);
        Assert.Contains("端口保留: ✗", report);
    }

    [Fact]
    public async Task DetectAsync_single_mapping_does_not_report_cone_or_symmetric()
    {
        using var only = new FakeStunServer(source => new IPEndPoint(PublicIp, source.Port));
        using var http = FakeHttp.Ok(PublicIp.ToString());
        var service = new NatDetectionService(http);

        var report = await service.DetectAsync(
            Options(Local(only, "A")), null, CancellationToken.None);

        Assert.Contains("映射行为: 无法判断（仅 1 个映射）", report);
        Assert.Contains("NAT 类型: 无法判断", report);
        Assert.DoesNotContain("映射行为: 锥形", report);
        Assert.DoesNotContain("映射行为: 对称型", report);
    }

    [Fact]
    public async Task DetectAsync_reports_port_preservation_using_the_real_source_port()
    {
        using var server = new FakeStunServer(source => new IPEndPoint(PublicIp, source.Port));
        using var http = FakeHttp.Ok(PublicIp.ToString());
        var service = new NatDetectionService(http);

        var report = await service.DetectAsync(
            Options(Local(server, "A")), null, CancellationToken.None);

        var sourcePort = server.SourcePorts.First();
        Assert.Contains($"本地端口 {sourcePort}", report);
        Assert.Contains("端口保留: ✓", report);
    }

    [Fact]
    public async Task DetectAsync_invalid_custom_server_returns_error_without_hanging()
    {
        using var http = FakeHttp.Failing();
        var service = new NatDetectionService(http);

        var stopwatch = Stopwatch.StartNew();
        var report = await service.DetectAsync("stun.example.com:70000", null, CancellationToken.None);
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"非法输入不应发起网络请求：{stopwatch.Elapsed}");
        Assert.Contains("格式无效", report);
        Assert.Contains("综合结论", report);
    }

    [Fact]
    public async Task DetectAsync_http_public_ip_failure_is_non_fatal()
    {
        using var server = new FakeStunServer(source => new IPEndPoint(PublicIp, source.Port));
        using var http = FakeHttp.Failing();
        var service = new NatDetectionService(http);

        var report = await service.DetectAsync(
            Options(Local(server, "A")), null, CancellationToken.None);

        Assert.Contains("ipify.org:  —", report);
        Assert.Contains("映射行为: 无法判断（仅 1 个映射）", report);
        Assert.Contains("NAT 类型: 无法判断", report);
    }

    [Fact]
    public void Classify_marks_direct_connection_when_mapped_ip_is_local()
    {
        var local = new[] { IPAddress.Parse("203.0.113.10") };
        var results = new[] { SuccessResult(IPAddress.Parse("203.0.113.10"), 50000) };

        var analysis = NatDetectionService.Classify(local, results, null, 50000);

        Assert.False(analysis.BehindNat);
        Assert.Equal(NatMappingBehavior.Unknown, analysis.Behavior);
        Assert.True(analysis.PortPreserved);
    }

    [Fact]
    public void Classify_marks_behind_nat_when_public_ip_differs_from_local()
    {
        var local = new[] { IPAddress.Parse("192.168.1.10") };
        var results = new[] { SuccessResult(PublicIp, 50000) };

        var analysis = NatDetectionService.Classify(local, results, null, 50000);

        Assert.True(analysis.BehindNat);
        Assert.True(analysis.PortPreserved);
    }

    [Fact]
    public void Classify_uses_http_ip_when_stun_has_no_mapping()
    {
        var local = new[] { IPAddress.Parse("192.168.1.10") };

        var analysis = NatDetectionService.Classify(
            local, Array.Empty<StunProbeResult>(), PublicIp, 0);

        Assert.True(analysis.BehindNat);
        Assert.Equal(NatMappingBehavior.Unknown, analysis.Behavior);
        Assert.Null(analysis.PortPreserved);
        Assert.Equal(PublicIp, analysis.PublicIp);
    }

    [Theory]
    [InlineData("stun.example.com", 3478)]
    [InlineData("stun.example.com:1234", 1234)]
    [InlineData("127.0.0.1", 3478)]
    public void TryParseServer_accepts_host_and_optional_port(string input, int expectedPort)
    {
        Assert.True(NatDetectionService.TryParseServer(input, out var server));
        Assert.Equal(expectedPort, server.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("stun.example.com:0")]
    [InlineData("stun.example.com:70000")]
    [InlineData("host:not-a-port")]
    [InlineData(":3478")]
    public void TryParseServer_rejects_invalid_input(string input)
    {
        Assert.False(NatDetectionService.TryParseServer(input, out _));
    }

    private static StunProbeResult SuccessResult(IPAddress ip, int port) =>
        new(new IPEndPoint(IPAddress.Loopback, 3478), StunProbeStatus.Success, new IPEndPoint(ip, port));
}

internal static class StunTestPacket
{
    /// <summary>构造带 XOR-MAPPED-ADDRESS 的 Binding Success 响应。</summary>
    internal static byte[] BindingSuccess(ReadOnlySpan<byte> transactionId, IPEndPoint mapped)
    {
        var address = mapped.Address.GetAddressBytes();
        var response = new byte[32];
        response[0] = 0x01;
        response[1] = 0x01;
        response[2] = 0x00;
        response[3] = 0x0C;
        response[4] = 0x21;
        response[5] = 0x12;
        response[6] = 0xA4;
        response[7] = 0x42;
        transactionId.CopyTo(response.AsSpan(8, 12));

        response[20] = 0x00;
        response[21] = 0x20;
        response[22] = 0x00;
        response[23] = 0x08;
        response[24] = 0x00;
        response[25] = 0x01;

        var xorPort = (ushort)(mapped.Port ^ 0x2112);
        response[26] = (byte)(xorPort >> 8);
        response[27] = (byte)xorPort;
        response[28] = (byte)(address[0] ^ 0x21);
        response[29] = (byte)(address[1] ^ 0x12);
        response[30] = (byte)(address[2] ^ 0xA4);
        response[31] = (byte)(address[3] ^ 0x42);
        return response;
    }
}

/// <summary>
/// 可配置的假 STUN 服务器：记录客户端源端口并返回指定映射端点；
/// <c>respond: false</c> 时只收不回，用来稳定复现「服务器不回包」的卡死条件。
/// </summary>
internal sealed class FakeStunServer : IDisposable
{
    private readonly UdpClient _server;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly Func<IPEndPoint, IPEndPoint> _map;
    private readonly bool _respond;
    private readonly int _responseDelayMs;

    public ConcurrentQueue<int> SourcePorts { get; } = new();
    public int Port { get; }

    public FakeStunServer(
        Func<IPEndPoint, IPEndPoint>? map = null,
        bool respond = true,
        int responseDelayMs = 0)
    {
        _map = map ?? (source => new IPEndPoint(IPAddress.Parse("203.0.113.10"), source.Port));
        _respond = respond;
        _responseDelayMs = responseDelayMs;
        _server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        Port = ((IPEndPoint)_server.Client.LocalEndPoint!).Port;
        _loop = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await _server.ReceiveAsync();
            }
            catch
            {
                break;
            }

            SourcePorts.Enqueue(received.RemoteEndPoint.Port);
            if (!_respond || received.Buffer.Length < 20) continue;

            var transactionId = new byte[12];
            Array.Copy(received.Buffer, 8, transactionId, 0, 12);
            if (_responseDelayMs > 0)
            {
                try
                {
                    await Task.Delay(_responseDelayMs, _cts.Token);
                }
                catch
                {
                    break;
                }
            }

            var response = StunTestPacket.BindingSuccess(transactionId, _map(received.RemoteEndPoint));
            try
            {
                await _server.SendAsync(response, response.Length, received.RemoteEndPoint);
            }
            catch
            {
                // 测试结束时的 socket 关闭竞争。
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _server.Dispose(); } catch { }
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}

/// <summary>假 STUN over TCP 服务器：按 2 字节长度前缀回包；respond=false 时只读不回。</summary>
internal sealed class FakeTcpStunServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private readonly bool _respond;

    public int Port { get; }

    public FakeTcpStunServer(bool respond = true)
    {
        _respond = respond;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token);
            }
            catch
            {
                break;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        var stream = client.GetStream();
                        var lengthBytes = new byte[2];
                        await stream.ReadExactlyAsync(lengthBytes.AsMemory(), _cts.Token);
                        var length = (lengthBytes[0] << 8) | lengthBytes[1];
                        if (length is < 20 or > 2048) return;

                        var message = new byte[length];
                        await stream.ReadExactlyAsync(message.AsMemory(), _cts.Token);
                        if (!_respond) return;

                        var transactionId = new byte[12];
                        Array.Copy(message, 8, transactionId, 0, 12);
                        var response = StunTestPacket.BindingSuccess(
                            transactionId, new IPEndPoint(IPAddress.Parse("203.0.113.7"), 45678));
                        var prefix = new[] { (byte)(response.Length >> 8), (byte)(response.Length & 0xFF) };
                        await stream.WriteAsync(prefix.AsMemory(), _cts.Token);
                        await stream.WriteAsync(response.AsMemory(), _cts.Token);
                        await stream.FlushAsync(_cts.Token);
                    }
                    catch
                    {
                        // 客户端超时断开属于预期路径。
                    }
                }
            });
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}

internal static class FakeHttp
{
    internal static HttpClient Ok(string content) => new(new FakeHttpHandler(
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(content)
        })));

    internal static HttpClient Failing() => new(new FakeHttpHandler(
        (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("blocked"))));

    internal static HttpClient Hanging() => new(new FakeHttpHandler(async (_, ct) =>
    {
        await Task.Delay(Timeout.Infinite, ct);
        return new HttpResponseMessage(HttpStatusCode.OK);
    }));
}

internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

    public FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        => _respond = respond;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
        => _respond(request, cancellationToken);
}
