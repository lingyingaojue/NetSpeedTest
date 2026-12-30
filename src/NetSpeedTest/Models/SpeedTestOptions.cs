namespace NetSpeedTest.Models;

public class SpeedTestOptions
{
    public int ThreadCount { get; set; } = 128;
    public int TestTimeoutSec { get; set; } = 60;
    public int AverageDelaySec { get; set; } = 10;
    public double RateWindowSec { get; set; } = 3.0;
    public int NicPollIntervalMs { get; set; } = 1000;
    public int ThreadRampUpMs { get; set; } = 50;
    public int LatencyPollIntervalMs { get; set; } = 1000;
    public string JitterTargetHost { get; set; } = "8.8.8.8";
    public int JitterPollIntervalMs { get; set; } = 1000;
    public string PacketLossTargetHost { get; set; } = "8.8.8.8";
    public int PacketLossPollIntervalMs { get; set; } = 1000;
    public bool CompensationEnabled { get; set; } = true;
    public double CompensationThreshold { get; set; } = 0.5;
    public int CompensationExtraThreads { get; set; } = 16;
    public int CompensationConfirmSec { get; set; } = 3;
    public bool AdaptiveThreadsEnabled { get; set; } = true;
    public int AdaptiveStartThreads { get; set; } = 2;

    private bool _includeVirtualAdapters;

    /// <summary>
    /// 是否允许虚拟网卡参与测速。
    /// </summary>
    public bool IncludeVirtualAdapters
    {
        get => _includeVirtualAdapters;
        set
        {
            if (_includeVirtualAdapters == value) return;
            _includeVirtualAdapters = value;
            AdapterFilterChanged?.Invoke();
        }
    }

    /// <summary>
    /// 虚拟网卡过滤条件发生变化。
    /// </summary>
    public event Action? AdapterFilterChanged;

    /// <summary>只复制设置值，不复制订阅者；最后更新网卡过滤，让观察者看到完整配置。</summary>
    internal void CopyFrom(SpeedTestOptions source)
    {
        ThreadCount = source.ThreadCount;
        TestTimeoutSec = source.TestTimeoutSec;
        AverageDelaySec = source.AverageDelaySec;
        RateWindowSec = source.RateWindowSec;
        NicPollIntervalMs = source.NicPollIntervalMs;
        ThreadRampUpMs = source.ThreadRampUpMs;
        LatencyPollIntervalMs = source.LatencyPollIntervalMs;
        JitterTargetHost = source.JitterTargetHost;
        JitterPollIntervalMs = source.JitterPollIntervalMs;
        PacketLossTargetHost = source.PacketLossTargetHost;
        PacketLossPollIntervalMs = source.PacketLossPollIntervalMs;
        CompensationEnabled = source.CompensationEnabled;
        CompensationThreshold = source.CompensationThreshold;
        CompensationExtraThreads = source.CompensationExtraThreads;
        CompensationConfirmSec = source.CompensationConfirmSec;
        AdaptiveThreadsEnabled = source.AdaptiveThreadsEnabled;
        AdaptiveStartThreads = source.AdaptiveStartThreads;
        IncludeVirtualAdapters = source.IncludeVirtualAdapters;
    }
}
