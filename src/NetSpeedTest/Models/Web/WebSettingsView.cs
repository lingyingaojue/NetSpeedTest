namespace NetSpeedTest.Models.Web;

/// <summary>
/// <c>/api/settings</c> 的响应（19 键：16 个测速选项 + theme/language/webServerEnabled）。
/// 属性名经 camelCase 序列化后与既有线上 JSON 逐字一致。
/// </summary>
public sealed class WebSettingsView
{
    public int ThreadCount { get; init; }

    public int TestTimeoutSec { get; init; }

    public int AverageDelaySec { get; init; }

    public double RateWindowSec { get; init; }

    public int NicPollIntervalMs { get; init; }

    public int ThreadRampUpMs { get; init; }

    public int LatencyPollIntervalMs { get; init; }

    public string JitterTargetHost { get; init; } = "";

    public int JitterPollIntervalMs { get; init; }

    public string PacketLossTargetHost { get; init; } = "";

    public int PacketLossPollIntervalMs { get; init; }

    public bool CompensationEnabled { get; init; }

    public double CompensationThreshold { get; init; }

    public int CompensationConfirmSec { get; init; }

    public bool AdaptiveThreadsEnabled { get; init; }

    public bool IncludeVirtualAdapters { get; init; }

    public string Theme { get; init; } = "";

    public string Language { get; init; } = "";

    public bool WebServerEnabled { get; init; }
}
