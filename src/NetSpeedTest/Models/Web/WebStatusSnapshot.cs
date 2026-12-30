namespace NetSpeedTest.Models.Web;

/// <summary>单个网卡的实时指标（<c>/api/status</c> 的 adapterMetrics 元素，6 键）。</summary>
public sealed class WebAdapterMetric
{
    public string AdapterId { get; init; } = "";

    public string AdapterName { get; init; } = "";

    public string? IpAddress { get; init; }

    public double? LatencyMs { get; init; }

    public double? WanLatencyMs { get; init; }

    public double? JitterMs { get; init; }
}

/// <summary>最近一次测速结果摘要（<c>/api/status</c> 的 recentResult，3 键）。</summary>
public sealed class WebRecentResult
{
    public double? DownloadMbps { get; init; }

    public double? UploadMbps { get; init; }

    public double? LatencyMs { get; init; }
}

/// <summary>
/// <c>/api/status</c> 的完整快照（25 键）。属性名经 camelCase 序列化后与既有线上 JSON 逐字一致。
/// </summary>
public sealed class WebStatusSnapshot
{
    // 只用于响应头，保持线上 JSON 的 25 个键和 running 的含义。
    internal bool Preparing { get; init; }

    public bool Running { get; init; }

    public string Status { get; init; } = "";

    public double? ElapsedSeconds { get; init; }

    public double? DownloadMbps { get; init; }

    public double? UploadMbps { get; init; }

    public double? TotalMbps { get; init; }

    public double? AverageMbps { get; init; }

    public double? AverageDownloadMbps { get; init; }

    public double? AverageUploadMbps { get; init; }

    public double? AverageTotalMbps { get; init; }

    public double? LatencyMs { get; init; }

    public double? WanLatencyMs { get; init; }

    public double? JitterMs { get; init; }

    public double? PacketLossPercent { get; init; }

    public long PacketLossSent { get; init; }

    public long PacketLossReceived { get; init; }

    public long? TotalBytes { get; init; }

    public int ActiveThreads { get; init; }

    public WebAdapterMetric[] AdapterMetrics { get; init; } = System.Array.Empty<WebAdapterMetric>();

    public string PacketLossScope { get; init; } = "global";

    public int ServerPort { get; init; }

    public string ServerUrl { get; init; } = "";

    public string[] SelectedAdapters { get; init; } = System.Array.Empty<string>();

    public string? CurrentProfile { get; init; }

    public WebRecentResult? RecentResult { get; init; }
}

/// <summary>
/// UI 线程超时时的降级状态（4 键）。字段比完整快照少，但键名与线上一致。
/// </summary>
public sealed class WebStatusDegraded
{
    public bool Running { get; init; }

    public string Status { get; init; } = "unavailable";

    public WebAdapterMetric[] AdapterMetrics { get; init; } = System.Array.Empty<WebAdapterMetric>();

    public string[] SelectedAdapters { get; init; } = System.Array.Empty<string>();
}
