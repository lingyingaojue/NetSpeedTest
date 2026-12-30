namespace NetSpeedTest.Models;

/// <summary>
/// 测速设置的统一夹取与交叉校验策略（P1-4）。
/// 设置页与 REST 写入共用这一份实现，边界仍来自 <see cref="SpeedOptionLimits"/>，
/// 避免同一套规则在多个入口各写一遍后漂移。
/// </summary>
public static class SpeedSettingsPolicy
{
    /// <summary>
    /// 按 <see cref="SpeedOptionLimits"/> 就地夹取所有单字段（越界静默收敛，保持既有 200 语义），
    /// 并把空白的丢包目标主机回落到默认值。
    /// </summary>
    public static void Clamp(SpeedTestOptions options)
    {
        System.ArgumentNullException.ThrowIfNull(options);

        options.ThreadCount = System.Math.Clamp(
            options.ThreadCount, SpeedOptionLimits.ThreadCountMin, SpeedOptionLimits.ThreadCountMax);
        options.TestTimeoutSec = System.Math.Clamp(
            options.TestTimeoutSec, SpeedOptionLimits.TestTimeoutSecMin, SpeedOptionLimits.TestTimeoutSecMax);
        options.AverageDelaySec = System.Math.Clamp(
            options.AverageDelaySec, SpeedOptionLimits.AverageDelaySecMin, SpeedOptionLimits.AverageDelaySecMax);
        options.RateWindowSec = System.Math.Clamp(
            options.RateWindowSec, SpeedOptionLimits.RateWindowSecMin, SpeedOptionLimits.RateWindowSecMax);
        options.NicPollIntervalMs = System.Math.Clamp(
            options.NicPollIntervalMs, SpeedOptionLimits.NicPollIntervalMsMin, SpeedOptionLimits.NicPollIntervalMsMax);
        options.ThreadRampUpMs = System.Math.Clamp(
            options.ThreadRampUpMs, SpeedOptionLimits.ThreadRampUpMsMin, SpeedOptionLimits.ThreadRampUpMsMax);
        options.LatencyPollIntervalMs = System.Math.Clamp(
            options.LatencyPollIntervalMs, SpeedOptionLimits.LatencyPollIntervalMsMin, SpeedOptionLimits.LatencyPollIntervalMsMax);
        options.JitterPollIntervalMs = System.Math.Clamp(
            options.JitterPollIntervalMs, SpeedOptionLimits.JitterPollIntervalMsMin, SpeedOptionLimits.JitterPollIntervalMsMax);
        options.PacketLossPollIntervalMs = System.Math.Clamp(
            options.PacketLossPollIntervalMs, SpeedOptionLimits.PacketLossPollIntervalMsMin, SpeedOptionLimits.PacketLossPollIntervalMsMax);
        options.CompensationThreshold = System.Math.Clamp(
            options.CompensationThreshold, SpeedOptionLimits.CompensationThresholdMin, SpeedOptionLimits.CompensationThresholdMax);
        options.CompensationConfirmSec = System.Math.Clamp(
            options.CompensationConfirmSec, SpeedOptionLimits.CompensationConfirmSecMin, SpeedOptionLimits.CompensationConfirmSecMax);

        options.AdaptiveStartThreads = System.Math.Clamp(options.AdaptiveStartThreads, 1, SpeedOptionLimits.ThreadCountMax);
        if (string.IsNullOrWhiteSpace(options.JitterTargetHost)) options.JitterTargetHost = "8.8.8.8";
        if (string.IsNullOrWhiteSpace(options.PacketLossTargetHost)) options.PacketLossTargetHost = "8.8.8.8";
    }

    /// <summary>
    /// 交叉字段语义校验（BUG-CLAMP-003 / 决策 D7）。单字段越界由 <see cref="Clamp"/> 静默夹取，
    /// 但 testTimeoutSec 小于 averageDelaySec 无法靠夹取唯一修复——测速会在平均速率窗口开启前结束，
    /// 得到空平均速率。返回非空错误信息表示调用方应拒绝写入（HTTP 400、不落盘）。
    /// </summary>
    public static string? Validate(SpeedTestOptions options)
    {
        if (options is null) return "options 不能为空";

        if (options.TestTimeoutSec < options.AverageDelaySec)
        {
            return $"testTimeoutSec({options.TestTimeoutSec}) 不得小于 averageDelaySec({options.AverageDelaySec})：" +
                   "测速时长必须不短于平均速率窗口，否则平均速率可能为空";
        }

        return null;
    }
}
