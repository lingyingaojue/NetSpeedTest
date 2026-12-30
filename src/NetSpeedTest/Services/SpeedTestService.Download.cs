using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using NetSpeedTest.Models;
using NetSpeedTest.Services.Net;

namespace NetSpeedTest.Services;

public partial class SpeedTestService
{
    public Task<(double avgMbps, double peakMbps, long totalBytes, double duration, List<RateDataPoint> history)>
        TestDownloadAsync(
            string url,
            Action<double, double, long>? onProgress = null,
            CancellationToken ct = default,
            HttpClient? client = null)
        => TestDownloadCoreAsync(url, onProgress, ct, client ?? _httpClient, null);

    private static async Task<(double avgMbps, double peakMbps, long totalBytes, double duration, List<RateDataPoint> history)>
        TestDownloadCoreAsync(string url, Action<double, double, long>? onProgress, CancellationToken ct,
            HttpClient client, TrafficState? traffic, CancellationToken testDeadline = default)
    {
        const int bufferSize = 64 * 1024;

        var stopwatch = Stopwatch.StartNew();
        long totalBytes = 0;
        var history = new List<RateDataPoint>();
        double lastReportTime = 0, peakMbps = 0;
        long lastReportBytes = 0;

        void Report(double elapsed)
        {
            if (totalBytes == lastReportBytes) return;
            var interval = elapsed - lastReportTime;
            var rate = interval > 0 ? (totalBytes - lastReportBytes) * 8.0 / (interval * 1_000_000.0) : 0;
            peakMbps = Math.Max(peakMbps, rate);
            history.Add(new RateDataPoint { TimeSeconds = elapsed, RateMbps = rate });
            lastReportTime = elapsed;
            lastReportBytes = totalBytes;
            onProgress?.Invoke(elapsed, rate, totalBytes);
        }

        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(TimeSpan.FromSeconds(10));
        // F-05：手动跟随重定向，逐跳校验目标为公网地址。
        using var response = await SendWithValidatedRedirectsAsync(
            client, url, TimeSpan.FromSeconds(10), headerCts.Token);
        headerCts.Token.ThrowIfCancellationRequested();
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);

        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(15));
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, bufferSize), readCts.Token);
                readCts.Token.ThrowIfCancellationRequested();
                if (bytesRead == 0)
                    break;

                totalBytes += bytesRead;
                // 逐块记账，不能依赖 200ms 节流的 UI 回调，也不能在 EOF 再加一次。
                traffic?.RecordDownload(bytesRead);
                var elapsed = stopwatch.Elapsed.TotalSeconds;
                if (elapsed - lastReportTime >= 0.2) Report(elapsed);
            }
        }
        catch (OperationCanceledException) when (totalBytes > 0 && ct.IsCancellationRequested && testDeadline.IsCancellationRequested)
        {
            // 持续下载可能在测速结束前始终没有 EOF。仅正常到时可结算已收到的有效载荷，
            // 缩容、外部取消及单次读取超时仍由调用方处理。
        }
        finally
        {
            stopwatch.Stop();
            ArrayPool<byte>.Shared.Return(buffer);
            // 短请求、最后一个不满采样周期的片段以及取消前已读的数据都要交付。
            Report(stopwatch.Elapsed.TotalSeconds);
        }

        if (totalBytes == 0) throw new InvalidDataException("下载响应没有有效载荷");
        var duration = stopwatch.Elapsed.TotalSeconds;
        var avgMbps = duration > 0 ? totalBytes * 8.0 / (duration * 1_000_000.0) : 0;
        return (avgMbps, peakMbps, totalBytes, duration, history);
    }

    private HttpClient CreateEgressClient(List<NetworkAdapterInfo> adapters, HttpClient? requestedClient,
        out bool isAdapterBound, out bool ownsClient)
    {
        var hasMultipleActiveAdapters = adapters.Count == 1
            && requestedClient == null
            && HasMultipleActiveAdapters();

        var resolved = ResolveEgressClientCore(
            adapters,
            requestedClient,
            hasMultipleActiveAdapters,
            CreateNicBoundClient,
            _httpClient);

        isAdapterBound = resolved.IsAdapterBound;
        ownsClient = resolved.OwnsClient;

        if (resolved.OwnsClient)
        {
            Logger.Log($"[NIC] 测速出口已绑定: {adapters[0].Name} ip={adapters[0].IPAddress ?? "null"}");
        }
        else if (resolved.BindFailed)
        {
            var message = $"网卡 {adapters[0].Name} 未获取可用 IPv4 地址，无法进行绑定测速";
            Logger.Log($"[NIC] {message}");
            throw new InvalidOperationException(message);
        }

        return resolved.Client;
    }

    /// <summary>
    /// F-05：允许的最大重定向跳数。
    /// </summary>

    internal static (HttpClient Client, bool IsAdapterBound, bool OwnsClient, bool BindFailed)
        ResolveEgressClientCore(
            IReadOnlyList<NetworkAdapterInfo> adapters,
            HttpClient? requestedClient,
            bool hasMultipleActiveAdapters,
            Func<NetworkAdapterInfo, HttpClient?> boundClientFactory,
            HttpClient fallbackClient)
    {
        if (requestedClient != null)
            return (requestedClient, true, false, false);

        if (adapters.Count == 1 && hasMultipleActiveAdapters)
        {
            var boundClient = boundClientFactory(adapters[0]);
            if (boundClient != null)
                return (boundClient, true, true, false);

            return (fallbackClient, false, false, true);
        }

        return (fallbackClient, false, false, false);
    }
}
