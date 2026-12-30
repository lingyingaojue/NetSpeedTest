namespace NetSpeedTest.Models;

/// <summary>
/// 单批丢包率探测结果。
/// </summary>
public sealed class PacketLossSample
{
    public int Sent { get; init; }

    public int Received { get; init; }

    public string Target { get; init; } = "";

    public string Method { get; init; } = "";

    /// <summary>
    /// 只有发送数为正且接收数在合法范围内时，本批才是有效测量。
    /// </summary>
    public bool IsValid => Sent > 0 && Received >= 0 && Received <= Sent;

    /// <summary>
    /// 本批丢包率（百分比，0~100）；无有效样本时为 null。
    /// </summary>
    public double? Percent => IsValid ? (Sent - Received) * 100.0 / Sent : null;
}
