namespace NetSpeedTest.Models;

/// <summary>
/// 测速结果模型
/// </summary>
public class SpeedTestResult
{
    // 仅供结算时区分提前停止与测量失败，导出和历史仍使用原有的 ErrorMessage。
    internal bool WasCancelled { get; set; }

    internal SpeedTestResult Snapshot()
    {
        var copy = (SpeedTestResult)MemberwiseClone();
        copy.DownloadRateHistory = DownloadRateHistory.Select(point => point.Snapshot()).ToList();
        copy.UrlDetails = UrlDetails.Select(detail => detail.Snapshot()).ToList();
        return copy;
    }

    /// <summary>
    /// 自增主键
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    /// 批次 ID（多网卡同时测速时同一次任务共享一个 BatchId）
    /// </summary>
    public string? BatchId { get; set; }

    /// <summary>
    /// 单网卡测速失败时的错误信息
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// 测速时间
    /// </summary>
    public DateTime Timestamp { get; set; } = DateTime.Now;

    /// <summary>
    /// 下载速率（Mbps）
    /// </summary>
    public double? DownloadMbps { get; set; }

    public double PeakMbps { get; set; }

    public double? UploadMbps { get; set; }

    public double? WanLatencyMs { get; set; }

    public double? AverageTotalMbps { get; set; }

    public long TotalBytes { get; set; }

    public string TestType { get; set; } = "";

    /// <summary>
    /// 内网平均延迟（ms）；未收到有效响应时为空。
    /// </summary>
    public double? LatencyMs { get; set; }

    /// <summary>
    /// 抖动（同一网卡、同一探测协议相邻有效 RTT 绝对差的均值，ms）
    /// </summary>
    public double? JitterMs { get; set; }

    /// <summary>
    /// 丢包率（百分比）；null 表示未测，0 表示实测无丢包
    /// </summary>
    public double? PacketLoss { get; set; }

    /// <summary>
    /// 使用的节点名称
    /// </summary>
    public string NodeName { get; set; } = string.Empty;

    /// <summary>
    /// 使用的网卡名称
    /// </summary>
    public string NetworkAdapterName { get; set; } = string.Empty;

    /// <summary>
    /// 网卡唯一标识（仅内存使用，用于多网卡质量指标归属）
    /// </summary>
    public string? NetworkAdapterId { get; set; }

    /// <summary>
    /// 下载字节数
    /// </summary>
    public long BytesDownloaded { get; set; }

    /// <summary>
    /// 上传字节数
    /// </summary>
    public long BytesUploaded { get; set; }

    /// <summary>
    /// 测速耗时（秒）
    /// </summary>
    public double DurationSeconds { get; set; }

    /// <summary>
    /// 并发线程数
    /// </summary>
    public int ThreadCount { get; set; }

    /// <summary>
    /// 速率波形数据（仅内存，不入库）
    /// </summary>
    public List<RateDataPoint> DownloadRateHistory { get; set; } = new();

    /// <summary>
    /// 每个 URL 的测速明细（仅内存，不入库）
    /// </summary>
    public List<UrlTestDetail> UrlDetails { get; set; } = new();
}
