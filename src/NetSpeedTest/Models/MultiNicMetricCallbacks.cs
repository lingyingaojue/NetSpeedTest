namespace NetSpeedTest.Models;

/// <summary>
/// 多网卡测速时，按网卡回传质量指标的委托集合。
/// </summary>
public sealed class MultiNicMetricCallbacks
{
    public Action<NetworkAdapterInfo, double>? OnLatency { get; init; }

    public Action<NetworkAdapterInfo, double>? OnWanLatency { get; init; }

    public Action<NetworkAdapterInfo, double>? OnJitterRtt { get; init; }

    /// <summary>每张网卡独立探测的有效批次；总样本回调也会收到同一批次一次。</summary>
    public Action<NetworkAdapterInfo, PacketLossSample>? OnPacketLoss { get; init; }
}
