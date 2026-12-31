using NetSpeedTest.Models;

namespace NetSpeedTest.ViewModels;

internal static class MeasurementSummary
{
    internal static bool MissingDirection(SpeedTestResult result, TestMode mode) =>
        (mode != TestMode.Upload && !result.DownloadMbps.HasValue) ||
        (mode != TestMode.Download && !result.UploadMbps.HasValue);

    internal static void Normalize(SpeedTestResult result, TestMode mode, bool cancelled = false)
    {
        result.TestType = mode.ToTestType();
        if (!cancelled && !string.IsNullOrEmpty(result.ErrorMessage))
        {
            result.DownloadMbps = result.UploadMbps = null;
            result.PeakMbps = 0;
        }
        if (mode == TestMode.Upload) result.DownloadMbps = null;
        if (mode == TestMode.Download) result.UploadMbps = null;
        result.AverageTotalMbps = result.DownloadMbps.HasValue || result.UploadMbps.HasValue
            ? (result.DownloadMbps ?? 0) + (result.UploadMbps ?? 0) : null;
    }

    internal static SpeedTestResult CreateBatch(List<SpeedTestResult> rows, TestMode mode, double combinedPeak = 0)
    {
        var batchId = Guid.NewGuid().ToString("N");
        var timestamp = DateTime.Now;
        foreach (var row in rows)
        {
            row.BatchId = batchId;
            row.Timestamp = timestamp;
            Normalize(row, mode, row.WasCancelled);
        }

        // Sum(double?) 会把全部缺测折成零；仅在至少有一张卡取得该方向的成绩时才求和。
        var result = new SpeedTestResult
        {
            BatchId = batchId, Timestamp = timestamp, NodeName = rows[0].NodeName,
            NetworkAdapterName = string.Join(", ", rows.Select(r => r.NetworkAdapterName)),
            DownloadMbps = rows.Any(r => r.DownloadMbps.HasValue) ? rows.Sum(r => r.DownloadMbps) : null,
            UploadMbps = rows.Any(r => r.UploadMbps.HasValue) ? rows.Sum(r => r.UploadMbps) : null,
            ErrorMessage = rows.All(r => !string.IsNullOrEmpty(r.ErrorMessage)) ? rows[0].ErrorMessage : null,
            BytesDownloaded = rows.Sum(r => r.BytesDownloaded),
            BytesUploaded = rows.Sum(r => r.BytesUploaded),
            // 下载是有效载荷，收发总量是网卡计数，不能由两个方向的字节数重新拼接。
            TotalBytes = rows.Sum(r => r.TotalBytes),
            UrlDetails = rows.SelectMany(r => r.UrlDetails).ToList()
        };
        Normalize(result, mode, rows.Any(r => r.WasCancelled));
        // 失败网卡的握手或错误响应也会产生流量，但不是测速峰值。
        var measured = rows.Where(r => r.AverageTotalMbps.HasValue).ToList();
        result.PeakMbps = measured.Count switch
        {
            0 => 0,
            1 => measured[0].PeakMbps,
            _ => combinedPeak
        };
        return result;
    }
}

internal sealed class PacketLossCounter
{
    private readonly object _sync = new();
    private long _sent, _received;

    public void Add(PacketLossSample sample)
    {
        if (!sample.IsValid) return;
        lock (_sync)
        {
            _sent += sample.Sent;
            _received += sample.Received;
        }
    }

    public (long Sent, long Received, double? Percent) Snapshot
    {
        get
        {
            lock (_sync)
                return (_sent, _received, _sent == 0 ? null : (_sent - _received) * 100d / _sent);
        }
    }
}
