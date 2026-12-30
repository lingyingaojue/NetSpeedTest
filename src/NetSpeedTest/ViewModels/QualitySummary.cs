using NetSpeedTest.Models;
using NetSpeedTest.Services.Net;

namespace NetSpeedTest.ViewModels;

internal enum QualityMetric { Lan, Wan, JitterRtt }

internal readonly record struct QualitySnapshot(double? Lan, double? Wan, double? Jitter)
{
    // 同一网卡只贡献一个值；延迟取有效网卡的均值，抖动沿用最差网卡的值。
    public static QualitySnapshot Combine(IEnumerable<QualitySnapshot> snapshots)
    {
        var values = snapshots.ToArray();
        return new(values.Average(s => s.Lan), values.Average(s => s.Wan), values.Max(s => s.Jitter));
    }

    public void ApplyTo(SpeedTestResult result) =>
        (result.LatencyMs, result.WanLatencyMs, result.JitterMs) = (Lan, Wan, Jitter);

    public void ApplyTo(AdapterRateItem item) =>
        (item.LatencyMs, item.WanLatencyMs, item.JitterMs) = (Lan, Wan, Jitter);
}

/// <summary>每张网卡从实际开测时独立计时。探测线程写入，UI 只读快照，不参与结算。</summary>
internal sealed class QualitySummary(double startedAt, double warmupSeconds)
{
    private sealed class Average
    {
        private double _sum, _warmedSum;
        private int _count, _warmedCount;

        public void Add(double value, bool warmed)
        {
            _sum += value;
            _count++;
            if (!warmed) return;
            _warmedSum += value;
            _warmedCount++;
        }

        // 短测或提前停止时，逐指标回退到全部有效样本，不能用最后一帧 UI 代替。
        public double? Value => _warmedCount > 0 ? _warmedSum / _warmedCount : _count > 0 ? _sum / _count : null;
    }

    private readonly object _sync = new();
    private readonly Average _lan = new(), _wan = new(), _jitter = new();
    private readonly Queue<double> _recentDifferences = new();
    private double? _previousRtt;
    private bool _previousWarmed;
    private QualitySnapshot _live;
    public PacketLossCounter Loss { get; } = new();

    public QualitySnapshot Live { get { lock (_sync) return _live; } }
    public QualitySnapshot Final { get { lock (_sync) return new(_lan.Value, _wan.Value, _jitter.Value); } }

    public void Record(QualityMetric metric, double rtt, double elapsed)
    {
        if (!double.IsFinite(rtt) || rtt <= 0) return;
        var warmed = elapsed >= startedAt + warmupSeconds;
        lock (_sync)
        {
            switch (metric)
            {
                case QualityMetric.Lan:
                    _lan.Add(rtt, warmed);
                    _live = _live with { Lan = rtt };
                    break;
                case QualityMetric.Wan:
                    _wan.Add(rtt, warmed);
                    _live = _live with { Wan = rtt };
                    break;
                case QualityMetric.JitterRtt:
                    if (_previousRtt is double previous)
                    {
                        var difference = Math.Abs(rtt - previous);
                        _jitter.Add(difference, warmed && _previousWarmed);
                        // 实时窗口最多 50 个 RTT，即 49 个相邻差；结算不受窗口截断影响。
                        _recentDifferences.Enqueue(difference);
                        if (_recentDifferences.Count > 49) _recentDifferences.Dequeue();
                        _live = _live with { Jitter = _recentDifferences.Average() };
                    }
                    _previousRtt = rtt;
                    _previousWarmed = warmed;
                    break;
            }
        }
    }

    public void Invalidate(QualitySignal signal)
    {
        lock (_sync)
        {
            switch (signal)
            {
                case QualitySignal.LanUnavailable: _live = _live with { Lan = null }; break;
                case QualitySignal.WanUnavailable: _live = _live with { Wan = null }; break;
                case QualitySignal.JitterUnavailable:
                    // 换协议或连续失败：禁止跨段求差，保留已经完成的有效差值。
                    _previousRtt = null;
                    _recentDifferences.Clear();
                    _live = _live with { Jitter = null };
                    break;
            }
        }
    }

    public static void ApplyFinal(IReadOnlyDictionary<string, QualitySummary> cards, PacketLossCounter loss,
        SpeedTestResult result, IReadOnlyList<SpeedTestResult>? rows = null)
    {
        if (rows == null)
        {
            // 单卡完成或任意模式取消时引擎没有返回分卡列表，仍结算所有已开测网卡。
            QualitySnapshot.Combine(cards.Values.Select(card => card.Final)).ApplyTo(result);
        }
        else
        {
            foreach (var row in rows)
            {
                if (row.NetworkAdapterId == null || !cards.TryGetValue(row.NetworkAdapterId, out var card)) continue;
                card.Final.ApplyTo(row);
                row.PacketLoss = card.Loss.Snapshot.Percent;
            }
            // 速度请求失败不等于探测失败。只按各指标是否有有效样本决定是否参与合计，
            // 与实时和取消路径一致；未能启动的网卡没有样本，不会被当成零。
            QualitySnapshot.Combine(rows.Select(r => new QualitySnapshot(r.LatencyMs, r.WanLatencyMs, r.JitterMs)))
                .ApplyTo(result);
        }
        result.PacketLoss = loss.Snapshot.Percent;
    }
}
