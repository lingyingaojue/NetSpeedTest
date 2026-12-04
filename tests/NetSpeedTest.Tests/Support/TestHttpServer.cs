using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NetSpeedTest.Tests.Support;

/// <summary>
/// 回环上的极简 HTTP/1.1 服务，用来替代 <see cref="HttpListener"/>。
/// 部分宿主（受限沙箱、未注册 URL ACL 的机器）里 <c>HttpListener.Start()</c> 会直接抛「句柄无效」，
/// 而 <see cref="TcpListener"/> 只依赖本机回环端口，不经过 http.sys。
/// 支持三种应答方式：固定状态码、脚本化状态码+Location（用完后回 200）、永远 302 指回自己。
/// </summary>
public sealed class TestHttpServer : IDisposable
{
    /// <summary>单次请求的最长等待时间，超时即放弃该连接，避免测试挂死。</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly CancellationToken _globalToken;
    private readonly (int Status, string? Location)[] _script;
    private readonly bool _alwaysRedirectToSelf;
    private readonly HashSet<Socket> _openSockets = new();
    private readonly object _socketGate = new();

    private int _requestCount;
    private int _lastBodyLength;
    private byte[] _lastBody = Array.Empty<byte>();
    private string? _lastMethod;
    private string? _lastContentType;
    private int _disposed;

    /// <summary>服务根地址，形如 <c>http://127.0.0.1:{port}/</c>。</summary>
    public string Url { get; }

    /// <summary>已收到的请求数。</summary>
    public int RequestCount => Volatile.Read(ref _requestCount);

    /// <summary>最近一次请求的 HTTP 方法。</summary>
    public string? LastMethod => Volatile.Read(ref _lastMethod);

    /// <summary>最近一次请求的 Content-Type 头。</summary>
    public string? LastContentType => Volatile.Read(ref _lastContentType);

    /// <summary>最近一次请求的请求体。</summary>
    public byte[] LastRequestBody => Volatile.Read(ref _lastBody);

    /// <summary>最近一次请求的请求体字节数。</summary>
    public int LastBodyLength => Volatile.Read(ref _lastBodyLength);

    /// <summary>对所有请求回同一个状态码。</summary>
    public TestHttpServer(int statusCode)
        : this(new[] { (statusCode, (string?)null) })
    {
    }

    /// <summary>
    /// 按脚本依次返回状态码与 Location，脚本用完后回 200。
    /// </summary>
    public TestHttpServer((int Status, string? Location)[] script)
        : this(script, alwaysRedirectToSelf: false)
    {
    }

    /// <summary>
    /// 按脚本应答；<paramref name="alwaysRedirectToSelf"/> 为 true 时忽略脚本，
    /// 对每个请求都回 302 且 Location 指向自己（用于验证重定向跳数上限）。
    /// </summary>
    public TestHttpServer((int Status, string? Location)[] script, bool alwaysRedirectToSelf)
    {
        _script = script ?? Array.Empty<(int, string?)>();
        _alwaysRedirectToSelf = alwaysRedirectToSelf;
        _globalToken = _cts.Token;

        // 直接让操作系统分配端口，避免「先探测空闲端口再绑定」的竞态。
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";

        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_globalToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_globalToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                // 单个连接在 accept 前被对端重置，不影响后续请求。
                if (_globalToken.IsCancellationRequested) return;
                continue;
            }
            catch
            {
                return;
            }

            _ = Task.Run(() => HandleConnectionAsync(client));
        }
    }

    private async Task HandleConnectionAsync(TcpClient client)
    {
        Socket? socket = null;
        try
        {
            socket = client.Client;
            lock (_socketGate) _openSockets.Add(socket);

            using var timeout = new CancellationTokenSource(RequestTimeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_globalToken, timeout.Token);
            var ct = linked.Token;

            await using var stream = client.GetStream();
            var reader = new RequestReader(stream);

            var requestLine = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (requestLine is null) return;

            var method = requestLine.Split(' ')[0];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null) return;
                if (line.Length == 0) break;

                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }

            // 只按 Content-Length 读请求体：被测路径都带定长请求体，
            // 分块传输没有需要断言的场景，直接忽略即可（随后立即应答并关闭连接）。
            var bodyLength = 0;
            if (headers.TryGetValue("Content-Length", out var rawLength)
                && int.TryParse(rawLength, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                bodyLength = Math.Clamp(parsed, 0, 8 * 1024 * 1024);
            }

            var body = bodyLength > 0
                ? await reader.ReadExactlyAsync(bodyLength, ct).ConfigureAwait(false)
                : Array.Empty<byte>();

            var requestIndex = Interlocked.Increment(ref _requestCount) - 1;
            Volatile.Write(ref _lastMethod, method);
            Volatile.Write(ref _lastContentType, headers.TryGetValue("Content-Type", out var contentType) ? contentType : null);
            Volatile.Write(ref _lastBody, body);
            Volatile.Write(ref _lastBodyLength, body.Length);

            var (status, location) = ResolveResponse(requestIndex);
            var response = BuildResponse(status, location);
            await stream.WriteAsync(response, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            // 客户端提前断开、请求不完整、读超时等：吞掉，绝不让测试基础设施把用例打崩。
        }
        finally
        {
            if (socket is not null)
            {
                lock (_socketGate) _openSockets.Remove(socket);
            }
            try { client.Dispose(); } catch { }
        }
    }

    private (int Status, string? Location) ResolveResponse(int requestIndex)
    {
        if (_alwaysRedirectToSelf) return (302, Url);
        if (requestIndex >= 0 && requestIndex < _script.Length) return _script[requestIndex];
        return (200, null);
    }

    private static byte[] BuildResponse(int status, string? location)
    {
        var builder = new StringBuilder(160);
        builder.Append("HTTP/1.1 ").Append(status).Append(' ').Append(ReasonPhrase(status)).Append("\r\n");
        if (!string.IsNullOrEmpty(location)) builder.Append("Location: ").Append(location).Append("\r\n");
        builder.Append("Content-Length: 0\r\n");
        builder.Append("Connection: close\r\n");
        builder.Append("\r\n");
        return Encoding.ASCII.GetBytes(builder.ToString());
    }

    private static string ReasonPhrase(int status) => status switch
    {
        200 => "OK",
        201 => "Created",
        204 => "No Content",
        301 => "Moved Permanently",
        302 => "Found",
        303 => "See Other",
        307 => "Temporary Redirect",
        308 => "Permanent Redirect",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "Status"
    };

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }

        lock (_socketGate)
        {
            foreach (var socket in _openSockets)
            {
                try { socket.Dispose(); } catch { }
            }
            _openSockets.Clear();
        }

        try { _cts.Dispose(); } catch { }
    }

    /// <summary>按行 / 按长度读取请求的缓冲包装，避免请求头跨 TCP 分段时丢字节。</summary>
    private sealed class RequestReader
    {
        private readonly Stream _stream;
        private readonly byte[] _buffer = new byte[1024];
        private int _start;
        private int _end;

        public RequestReader(Stream stream) => _stream = stream;

        /// <summary>读一行（不含行尾）；连接在行中途结束则返回 null。</summary>
        public async ValueTask<string?> ReadLineAsync(CancellationToken ct)
        {
            var builder = new StringBuilder(64);
            while (true)
            {
                var value = await ReadByteAsync(ct).ConfigureAwait(false);
                if (value < 0) return null;
                if (value == '\n')
                {
                    if (builder.Length > 0 && builder[^1] == '\r') builder.Length--;
                    return builder.ToString();
                }
                builder.Append((char)value);
            }
        }

        /// <summary>读指定长度的请求体；对端提前断开时返回已读到的部分。</summary>
        public async ValueTask<byte[]> ReadExactlyAsync(int count, CancellationToken ct)
        {
            var result = new byte[count];
            var written = 0;
            while (written < count)
            {
                if (_start < _end)
                {
                    var take = Math.Min(count - written, _end - _start);
                    Array.Copy(_buffer, _start, result, written, take);
                    _start += take;
                    written += take;
                    continue;
                }

                _end = await _stream.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                _start = 0;
                if (_end <= 0) break;
            }

            return written == count ? result : result[..written];
        }

        private async ValueTask<int> ReadByteAsync(CancellationToken ct)
        {
            if (_start >= _end)
            {
                _end = await _stream.ReadAsync(_buffer.AsMemory(), ct).ConfigureAwait(false);
                _start = 0;
                if (_end <= 0) return -1;
            }

            return _buffer[_start++];
        }
    }
}
