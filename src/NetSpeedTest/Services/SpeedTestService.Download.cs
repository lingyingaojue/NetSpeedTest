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
    public async Task<(double avgMbps, double peakMbps, long totalBytes, double duration, List<RateDataPoint> history)>
        TestDownloadAsync(
            string url,
            Action<double, double, long>? onProgress = null,
            CancellationToken ct = default,
            HttpClient? client = null)
    {
        const int bufferSize = 64 * 1024;

        var stopwatch = Stopwatch.StartNew();
        long totalBytes = 0;
        var rateSamples = new List<double>();
        var history = new List<RateDataPoint>();

        using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        headerCts.CancelAfter(TimeSpan.FromSeconds(10));
        // F-05：手动跟随重定向，逐跳校验目标为公网地址。
        using var response = await SendWithValidatedRedirectsAsync(
            client ?? _httpClient, url, TimeSpan.FromSeconds(10), headerCts.Token);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);

        try
        {
            double lastReportTime = 0;
            long lastReportBytes = 0;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(15));
                var bytesRead = await stream.ReadAsync(buffer.AsMemory(0, bufferSize), readCts.Token);
                if (bytesRead == 0)
                    break;

                totalBytes += bytesRead;
                var elapsed = stopwatch.Elapsed.TotalSeconds;

                if (elapsed - lastReportTime >= 0.2)
                {
                    var dur = elapsed - lastReportTime;
                    var bytes = totalBytes - lastReportBytes;
                    var rateMbps = (bytes * 8.0) / (dur * 1_000_000.0);

                    rateSamples.Add(rateMbps);
                    history.Add(new RateDataPoint { TimeSeconds = elapsed, RateMbps = rateMbps });

                    onProgress?.Invoke(elapsed, rateMbps, totalBytes);

                    lastReportTime = elapsed;
                    lastReportBytes = totalBytes;
                }
            }

            stopwatch.Stop();

            var avgMbps = rateSamples.Count > 0 ? rateSamples.Average() : 0;
            var peakMbps = rateSamples.Count > 0 ? rateSamples.Max() : 0;

            return (avgMbps, peakMbps, totalBytes, stopwatch.Elapsed.TotalSeconds, history);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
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
