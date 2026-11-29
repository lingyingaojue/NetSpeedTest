using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace NetSpeedTest.Services;

/// <summary>
/// STUN Binding 探测结果状态。
/// </summary>
internal enum StunProbeStatus
{
    Success = 0,
    Timeout = 1,
    SendFailed = 2
}

/// <summary>
/// 单个 STUN 服务器的探测结果。
/// </summary>
internal readonly record struct StunProbeResult(IPEndPoint Server, StunProbeStatus Status, IPEndPoint? Mapped);

/// <summary>
/// 一次 STUN Binding 请求（含随机 Transaction ID）。
/// </summary>
internal readonly record struct StunBindingRequest(byte[] Bytes, byte[] TransactionId);

/// <summary>
/// STUN（RFC 5389）Binding 探测原语：只实现工具所需的请求、响应解析与有界探测。
///
/// 这里的核心约束是「绝不允许无上限的网络等待」：旧实现使用
/// <c>UdpClient.ReceiveAsync()</c> 而不带 <see cref="CancellationToken"/>，
/// 服务器不回包时接收任务永不完成，整个 NAT 检测会一直停在「检测中...」。
/// 本类所有接收都由 <see cref="Socket.ReceiveFromAsync(Memory{byte}, SocketFlags, EndPoint, CancellationToken)"/>
/// 配合带截止时间的 linked token 完成。
/// </summary>
internal static class StunProbe
{
    internal const int HeaderLength = 20;
    internal const uint MagicCookie = 0x2112A442;

    private const int MaxDatagramSize = 2048;
    private const int FirstRoundWindowMs = 1200;
    private const ushort BindingRequestType = 0x0001;
    private const ushort BindingSuccessType = 0x0101;
    private const ushort XorMappedAddressAttribute = 0x0020;
    private const ushort MappedAddressAttribute = 0x0001;

    /// <summary>创建一个绑定到 IPv4 任意地址的 UDP socket，并返回系统分配的本地端口。</summary>
    internal static Socket CreateUdpSocket(out int localPort)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            DisableUdpConnectionReset(socket);
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            localPort = ((IPEndPoint)socket.LocalEndPoint!).Port;
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Windows 在 UDP 收到 ICMP Port Unreachable 时会把下一次接收报成 WSAECONNRESET，
    /// 一次 ICMP 不应中断对其他 STUN 服务器的等待。SIO_UDP_CONNRESET 关闭该上报。
    /// </summary>
    private static void DisableUdpConnectionReset(Socket socket)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            // SIO_UDP_CONNRESET = 0x9800000C
            socket.IOControl(unchecked((int)0x9800000C), new byte[4], null);
        }
        catch
        {
            // 非关键优化：不支持该 ioctl 时保持默认行为。
        }
    }

    /// <summary>构造一个无属性的 STUN Binding 请求。</summary>
    internal static StunBindingRequest CreateBindingRequest()
    {
        var bytes = new byte[HeaderLength];
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0, 2), BindingRequestType);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4, 4), MagicCookie);

        var transactionId = new byte[12];
        RandomNumberGenerator.Fill(transactionId);
        transactionId.CopyTo(bytes, 8);
        return new StunBindingRequest(bytes, transactionId);
    }

    /// <summary>
    /// 解析 STUN Binding Success 并校验 Transaction ID；支持 XOR-MAPPED-ADDRESS 与
    /// 兼容旧的 MAPPED-ADDRESS。任何畸形长度都返回 false，不抛异常、不越界。
    /// </summary>
    internal static bool TryParseBindingSuccess(
        ReadOnlySpan<byte> datagram,
        ReadOnlySpan<byte> transactionId,
        out IPEndPoint? mapped)
    {
        mapped = null;
        if (datagram.Length < HeaderLength || transactionId.Length != 12) return false;
        if ((datagram[0] & 0xC0) != 0) return false;
        if (BinaryPrimitives.ReadUInt16BigEndian(datagram[..2]) != BindingSuccessType) return false;
        if (BinaryPrimitives.ReadUInt32BigEndian(datagram.Slice(4, 4)) != MagicCookie) return false;
        if (!datagram.Slice(8, 12).SequenceEqual(transactionId)) return false;

        var messageLength = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(2, 2));
        var messageEnd = HeaderLength + messageLength;
        if (messageEnd > datagram.Length) return false;

        var offset = HeaderLength;
        IPEndPoint? xorMapped = null;
        IPEndPoint? plainMapped = null;
        while (offset + 4 <= messageEnd)
        {
            var attributeType = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(offset, 2));
            var attributeLength = BinaryPrimitives.ReadUInt16BigEndian(datagram.Slice(offset + 2, 2));
            var valueOffset = offset + 4;
            if (valueOffset + attributeLength > messageEnd) return false;

            var value = datagram.Slice(valueOffset, attributeLength);
            if (attributeType == XorMappedAddressAttribute && xorMapped == null)
            {
                if (TryDecodeAddress(value, xor: true, out var endpoint)) xorMapped = endpoint;
            }
            else if (attributeType == MappedAddressAttribute && plainMapped == null)
            {
                if (TryDecodeAddress(value, xor: false, out var endpoint)) plainMapped = endpoint;
            }

            // 属性值按 4 字节对齐，padding 由发送方补零。
            offset = valueOffset + ((attributeLength + 3) & ~3);
        }

        mapped = xorMapped ?? plainMapped;
        return mapped != null;
    }

    private static bool TryDecodeAddress(ReadOnlySpan<byte> value, bool xor, out IPEndPoint? endpoint)
    {
        endpoint = null;
        if (value.Length < 8 || value[0] != 0) return false;
        if (value[1] != 0x01) return false; // 仅支持 IPv4 family

        var port = BinaryPrimitives.ReadUInt16BigEndian(value.Slice(2, 2));
        var addressBytes = value.Slice(4, 4).ToArray();
        if (xor)
        {
            port ^= 0x2112;
            addressBytes[0] ^= (byte)((MagicCookie >> 24) & 0xFF);
            addressBytes[1] ^= (byte)((MagicCookie >> 16) & 0xFF);
            addressBytes[2] ^= (byte)((MagicCookie >> 8) & 0xFF);
            addressBytes[3] ^= (byte)(MagicCookie & 0xFF);
        }

        endpoint = new IPEndPoint(new IPAddress(addressBytes), port);
        return true;
    }

    /// <summary>
    /// 在同一个 socket 上并发探测多个 STUN 服务器：
    /// 先发送全部请求，再按 Transaction ID 匹配响应；首轮未响应的服务器在剩余预算内重发一次。
    /// 总耗时不超过 <paramref name="budget"/>，响应乱序或部分服务器不回包都不会阻塞其他结果。
    /// </summary>
    internal static async Task<IReadOnlyList<StunProbeResult>> QueryManyAsync(
        Socket socket,
        IReadOnlyList<IPEndPoint> servers,
        TimeSpan budget,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(socket);
        ArgumentNullException.ThrowIfNull(servers);
        if (servers.Count == 0) return Array.Empty<StunProbeResult>();

        var totalBudget = budget > TimeSpan.Zero ? budget : TimeSpan.Zero;
        var stopwatch = Stopwatch.StartNew();
        if (totalBudget <= TimeSpan.Zero)
            return servers.Select(s => new StunProbeResult(s, StunProbeStatus.Timeout, null)).ToArray();

        var results = new StunProbeResult?[servers.Count];
        var pending = new List<PendingRequest>();

        SendRound(socket, servers, Enumerable.Range(0, servers.Count), results, pending);
        var firstWindow = TimeSpan.FromMilliseconds(Math.Min(FirstRoundWindowMs, totalBudget.TotalMilliseconds));
        await ReceiveUntilAsync(socket, pending, results, firstWindow, ct);
        pending.Clear();

        var remaining = totalBudget - stopwatch.Elapsed;
        if (remaining > TimeSpan.FromMilliseconds(20))
        {
            var unanswered = new List<int>();
            for (var i = 0; i < servers.Count; i++)
                if (results[i] == null) unanswered.Add(i);

            if (unanswered.Count > 0)
            {
                SendRound(socket, servers, unanswered, results, pending);
                await ReceiveUntilAsync(socket, pending, results, remaining, ct);
                pending.Clear();
            }
        }

        var final = new StunProbeResult[servers.Count];
        for (var i = 0; i < servers.Count; i++)
            final[i] = results[i] ?? new StunProbeResult(servers[i], StunProbeStatus.Timeout, null);
        return final;
    }

    private static void SendRound(
        Socket socket,
        IReadOnlyList<IPEndPoint> servers,
        IEnumerable<int> indices,
        StunProbeResult?[] results,
        List<PendingRequest> pending)
    {
        foreach (var index in indices)
        {
            var request = CreateBindingRequest();
            try
            {
                socket.SendTo(request.Bytes, SocketFlags.None, servers[index]);
                pending.Add(new PendingRequest(index, servers[index], request.TransactionId));
            }
            catch (SocketException)
            {
                results[index] = new StunProbeResult(servers[index], StunProbeStatus.SendFailed, null);
            }
        }
    }

    private static async Task ReceiveUntilAsync(
        Socket socket,
        List<PendingRequest> pending,
        StunProbeResult?[] results,
        TimeSpan window,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        var buffer = new byte[MaxDatagramSize];

        while (pending.Count > 0)
        {
            var remaining = window - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            ct.ThrowIfCancellationRequested();

            using var receiveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            receiveCts.CancelAfter(remaining);
            try
            {
                var received = await socket.ReceiveFromAsync(
                    buffer.AsMemory(), SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), receiveCts.Token);
                if (TryConsumeResponse(buffer, received.ReceivedBytes, pending, out var request, out var result))
                    results[request.Index] = result;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                break;
            }
            catch (SocketException)
            {
                // ICMP Port Unreachable 等瞬时错误不应终止整批探测；稍后继续等待其他服务器。
                await Task.Delay(10, ct);
            }
        }
    }

    /// <summary>
    /// Hairpin 自返探测：复用映射 socket，向自己的公网映射端点发送请求；
    /// 只有收到带同一 Transaction ID 的回环报文（请求回显或 Binding 响应）才算支持。
    /// </summary>
    internal static async Task<bool> ProbeHairpinAsync(
        Socket socket,
        IPEndPoint ownMappedEndpoint,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var request = CreateBindingRequest();
        try
        {
            socket.SendTo(request.Bytes, SocketFlags.None, ownMappedEndpoint);
        }
        catch (SocketException)
        {
            return false;
        }

        var stopwatch = Stopwatch.StartNew();
        var buffer = new byte[MaxDatagramSize];
        while (stopwatch.Elapsed < timeout)
        {
            var remaining = timeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            ct.ThrowIfCancellationRequested();

            using var receiveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            receiveCts.CancelAfter(remaining);
            try
            {
                var received = await socket.ReceiveFromAsync(
                    buffer.AsMemory(), SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), receiveCts.Token);
                if (IsMatchingHairpinDatagram(buffer, received.ReceivedBytes, request.TransactionId)) return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return false;
            }
            catch (SocketException)
            {
                await Task.Delay(10, ct);
            }
        }

        return false;
    }

    /// <summary>
    /// STUN over TCP：按 RFC 5389 的 2 字节长度前缀（长度包含 20 字节 STUN 头）发送与读取，
    /// 响应从偏移 0 直接解析。整个连接受 linked token 的硬超时约束。
    /// </summary>
    internal static async Task<IPEndPoint?> QueryTcpAsync(IPEndPoint server, TimeSpan timeout, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        var token = linked.Token;

        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(server.Address, server.Port, token);
            var stream = tcp.GetStream();
            var request = CreateBindingRequest();

            var prefix = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(prefix, (ushort)request.Bytes.Length);
            await stream.WriteAsync(prefix.AsMemory(), token);
            await stream.WriteAsync(request.Bytes.AsMemory(), token);
            await stream.FlushAsync(token);

            var lengthBytes = new byte[2];
            await stream.ReadExactlyAsync(lengthBytes.AsMemory(), token);
            var messageLength = BinaryPrimitives.ReadUInt16BigEndian(lengthBytes);
            if (messageLength is < HeaderLength or > MaxDatagramSize) return null;

            var message = new byte[messageLength];
            await stream.ReadExactlyAsync(message.AsMemory(), token);
            return TryParseBindingSuccess(message, request.TransactionId, out var mapped) ? mapped : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 在同步方法中处理收到的报文（ref struct 不能出现在 async 方法里），
    /// 按 Transaction ID 从 pending 中取出对应请求。
    /// </summary>
    private static bool TryConsumeResponse(
        byte[] buffer,
        int receivedBytes,
        List<PendingRequest> pending,
        out PendingRequest request,
        out StunProbeResult result)
    {
        request = default;
        result = default;
        if (receivedBytes < HeaderLength) return false;

        var datagram = buffer.AsSpan(0, receivedBytes);
        if (BinaryPrimitives.ReadUInt32BigEndian(datagram.Slice(4, 4)) != MagicCookie) return false;

        var transactionId = datagram.Slice(8, 12);
        var match = -1;
        for (var i = 0; i < pending.Count; i++)
        {
            if (pending[i].TransactionId.AsSpan().SequenceEqual(transactionId)) { match = i; break; }
        }
        if (match < 0) return false;

        request = pending[match];
        pending.RemoveAt(match);
        result = TryParseBindingSuccess(datagram, request.TransactionId, out var mapped) && mapped != null
            ? new StunProbeResult(request.Server, StunProbeStatus.Success, mapped)
            : new StunProbeResult(request.Server, StunProbeStatus.Timeout, null);
        return true;
    }

    /// <summary>Hairpin 回环报文要么是请求回显，要么是对该 Transaction ID 的 Binding 响应。</summary>
    private static bool IsMatchingHairpinDatagram(byte[] buffer, int receivedBytes, byte[] transactionId)
    {
        if (receivedBytes < HeaderLength) return false;
        var datagram = buffer.AsSpan(0, receivedBytes);
        if (BinaryPrimitives.ReadUInt32BigEndian(datagram.Slice(4, 4)) != MagicCookie) return false;
        if (datagram.Slice(8, 12).SequenceEqual(transactionId)) return true;
        return TryParseBindingSuccess(datagram, transactionId, out _);
    }

    private readonly record struct PendingRequest(int Index, IPEndPoint Server, byte[] TransactionId);
}
