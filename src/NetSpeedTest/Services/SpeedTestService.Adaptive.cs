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
    private int GetAutomaticAdaptiveMax()
    {
        // 自适应线程硬上限：1024
        return 1024;
    }

    // ====== 共享监控方法 ======

    internal sealed class AdaptiveController
    {
        private readonly object _sync = new();
        private readonly SemaphoreSlim _wake;
        private readonly Action<int>? _onActive;
        private readonly Queue<int> _freeSlots = new();
        private readonly CancellationTokenSource?[] _slotCancel;
        private readonly List<int> _capacities = new();
        private readonly List<Task> _workers = new();
        private readonly Queue<double> _recentRates = new();
        private readonly int _testTimeoutSec;

        private Func<int, CancellationToken, Task>? _body;
        private CancellationTokenSource? _workerCts;
        private Task? _pulseTask;
        private Task? _trimTask;
        private int _waiting;

        private int _current;
        private int _target;
        private int _peak;
        private int _capacity;
        private int _capacityIndex;
        private int _bestTarget = 1;
        private double _bestRate;
        private int _evalCount;
        private int _noGainCount;
        private int _declineCount;
        // F-07：PulseLoop 与 UI 观察线程并发访问，必须保证可见性。
        private volatile bool _increaseAllowed = true;
        private DateTime _nextCapacityEvalUtc;
        private DateTime _nextReevaluateUtc;
        private DateTime _cooldownUntilUtc;
        private double _pulseIntervalMs = 200;

        private int _lastReported = -1;
        private DateTime _lastReportUtc;

        public int MaxBase { get; }
        public int Current => Volatile.Read(ref _current);
        public int Peak => Volatile.Read(ref _peak);
        public int Target => Volatile.Read(ref _target);
        public int Capacity => Volatile.Read(ref _capacity);
        internal int WorkerCount { get { lock (_sync) return _workers.Count; } }

        public AdaptiveController(int maxBase, int startThreads, int testTimeoutSec, Action<int>? onActive)
        {
            MaxBase = Math.Max(1, maxBase);
            _testTimeoutSec = Math.Max(10, testTimeoutSec);
            _wake = new SemaphoreSlim(0, MaxBase);
            _slotCancel = new CancellationTokenSource?[MaxBase];
            _onActive = onActive;

            foreach (var level in new[] { 128, 256, 512, 1024 })
            {
                if (level < MaxBase) _capacities.Add(level);
            }
            _capacities.Add(MaxBase);
            _capacities = _capacities.Distinct().OrderBy(x => x).ToList();
            _capacity = _capacities[0];
            _target = Math.Clamp(startThreads, 1, _capacity);
            _bestTarget = _target;
            for (var i = 0; i < MaxBase; i++) _freeSlots.Enqueue(i);
        }

        public void StartWorkers(CancellationToken global, Func<int, CancellationToken, Task> body)
        {
            lock (_sync)
            {
                if (_pulseTask != null) throw new InvalidOperationException("控制器已经启动");
                _body = body;
                _workerCts = CancellationTokenSource.CreateLinkedTokenSource(global);
                var token = _workerCts.Token;
                EnsureWorkersLocked();
                _pulseTask = Task.Run(() => PulseLoopAsync(token));
            }
        }

        public void Stop()
        {
            try { _workerCts?.Cancel(); } catch { }
        }

        public async Task WaitAsync()
        {
            if (_pulseTask == null) return;
            await _pulseTask.ConfigureAwait(false);
            // 加压循环只在取消时结束；之后不能再补建任务，最后一轮裁剪也要一起收尾。
            Task drain;
            lock (_sync) drain = Task.WhenAll(Task.WhenAll(_workers), _trimTask ?? Task.CompletedTask);
            try { await drain.ConfigureAwait(false); }
            finally
            {
                lock (_sync)
                {
                    _workerCts?.Dispose();
                    _workerCts = null;
                    if (_lastReported > 0) ReportActiveLocked(force: true);
                }
            }
        }

        // 容量只是上限。按目标补齐任务，缩容后复用等待中的任务，不因重新扩容而重复创建。
        private void EnsureWorkersLocked()
        {
            if (_workerCts == null) return;
            var token = _workerCts.Token;
            while (_workers.Count < _target && !token.IsCancellationRequested)
            {
                var workerId = _workers.Count;
                _workers.Add(Task.Run(() => WorkerLoopAsync(workerId, token)));
            }
        }

        private async Task WorkerLoopAsync(int workerId, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                int slot;
                try { slot = await AcquireAsync(ct); }
                catch (OperationCanceledException) { break; }

                try
                {
                    // 槽位由当前 worker 独占，直到 finally 中释放；裁剪只取消，不释放。
                    var token = _slotCancel[slot]!.Token;
                    if (!token.IsCancellationRequested) await _body!(workerId, token);
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) break;
                    // 槽位被主动裁剪：释放后回到等待队列
                    continue;
                }
                catch
                {
                    try { await Task.Delay(200, ct); } catch { break; }
                }
                finally
                {
                    Release(slot);
                }
            }
        }

        private async Task PulseLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay((int)Math.Clamp(_pulseIntervalMs, 100, 2000), ct);
                }
                catch (OperationCanceledException) { break; }

                // F-07：volatile 读取，避免看到过期的允许位与容量。
                if (!_increaseAllowed) continue;
                SetTarget(Math.Min(Volatile.Read(ref _target) + 2, Volatile.Read(ref _capacity)));
            }
        }

        public async Task<int> AcquireAsync(CancellationToken ct)
        {
            while (true)
            {
                Task wait;
                lock (_sync)
                {
                    ct.ThrowIfCancellationRequested();
                    if (_current < _target)
                    {
                        var slot = _freeSlots.Dequeue();
                        _current++;
                        if (_current > _peak) _peak = _current;
                        _slotCancel[slot] = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        ReportActiveLocked(force: _current == _target && _lastReported < _target);
                        return slot;
                    }
                    _waiting++;
                    wait = _wake.WaitAsync(ct);
                }
                try { await wait.ConfigureAwait(false); }
                finally { lock (_sync) _waiting--; }
            }
        }

        private void WakeWaitersLocked()
        {
            // 没有等待者时不要积攒许可，否则缩容时会循环消耗旧许可。
            var count = Math.Min(_waiting, _target - _current) - _wake.CurrentCount;
            if (count > 0) _wake.Release(count);
        }

        public void Release(int slot)
        {
            lock (_sync)
            {
                if (_slotCancel[slot] is not { } old) return;
                _current--;
                _freeSlots.Enqueue(slot);
                _slotCancel[slot] = null;
                old.Dispose();
                ReportActiveLocked();
                WakeWaitersLocked();
            }
        }

        public void SetTarget(int target)
        {
            lock (_sync)
            {
                // F-07：容量与目标必须在同一临界区内读取，保证裁剪决策自洽。
                _target = Math.Clamp(target, 1, _capacity);
                EnsureWorkersLocked();
                WakeWaitersLocked();
                if (_target < _current && _trimTask == null && _workerCts is { IsCancellationRequested: false })
                {
                    var token = _workerCts.Token;
                    _trimTask = Task.Run(() => TrimSlotsAsync(token));
                }
            }
        }

        private async Task TrimSlotsAsync(CancellationToken ct)
        {
            // 每批重新核算目标，跳过尚在收尾的请求。不能跨延时保存槽号，槽位可能已被复用。
            var batch = new List<Task>(8);
            while (!ct.IsCancellationRequested)
            {
                batch.Clear();
                lock (_sync)
                {
                    var keep = _target;
                    foreach (var slot in _slotCancel)
                    {
                        if (slot == null || slot.IsCancellationRequested) continue;
                        if (keep-- > 0) continue;
                        // CancelAsync 同步标记取消，回调在锁外执行，不与 Release 中的 Dispose 争用。
                        batch.Add(slot.CancelAsync());
                        if (batch.Count == 8) break;
                    }
                    if (batch.Count == 0) { _trimTask = null; return; }
                }
                await Task.WhenAll(batch).ConfigureAwait(false);
                try { await Task.Delay(200, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        public void Observe(double throughput, bool compensating, double elapsed)
        {
            var now = DateTime.UtcNow;
            // F-07：_recentRates 会被 NIC 监控线程写入、被 PulseLoop/裁剪路径读取，
            // 队列的入队出队与快照都必须在 _sync 内完成，否则并发枚举会抛
            // "Collection was modified"。
            lock (_sync)
            {
                _recentRates.Enqueue(throughput);
                while (_recentRates.Count > 10) _recentRates.Dequeue();
            }

            if (compensating)
            {
                _increaseAllowed = false;
                _evalCount = 0;
                // F-07：_bestTarget/_capacity 的读写统一在 _sync 内。
                int bestTarget, capacity;
                lock (_sync) { bestTarget = _bestTarget; capacity = _capacity; }
                SetTarget(Math.Min(bestTarget, capacity));
                return;
            }

            if (now < _cooldownUntilUtc) return;

            var previousBest = _bestRate;
            if (throughput > _bestRate)
            {
                _bestRate = throughput;
                lock (_sync)
                {
                    _bestTarget = Math.Min(Volatile.Read(ref _target), _capacity);
                }
            }

            var cv = ComputeCv();
            var deadbandPct = Math.Clamp(0.02 + cv * 1.5, 0.02, 0.05);
            var requiredGain = previousBest > 0 ? previousBest * deadbandPct : 0;
            var gain = throughput - previousBest;

            if (gain >= requiredGain && (previousBest <= 0 || throughput >= previousBest * 0.98))
            {
                _noGainCount = 0;
                _declineCount = 0;
                _pulseIntervalMs = Math.Max(100, _pulseIntervalMs * 0.75);
                _increaseAllowed = true;
            }
            else if (throughput >= previousBest * 0.98)
            {
                _noGainCount++;
                _pulseIntervalMs = Math.Min(2000, _pulseIntervalMs * 1.5);
                if (_noGainCount >= 2)
                {
                    _increaseAllowed = false;
                    int bestTarget, capacity;
                    lock (_sync) { bestTarget = _bestTarget; capacity = _capacity; }
                    SetTarget(Math.Min(bestTarget, capacity));
                    _nextReevaluateUtc = now.AddSeconds(30);
                    _noGainCount = 0;
                }
            }
            else if (throughput < previousBest * 0.95)
            {
                _declineCount++;
                if (_declineCount >= 3)
                {
                    DowngradeCapacity(now);
                }
            }
            else
            {
                _noGainCount = 0;
            }

            if (!_increaseAllowed && now >= _nextReevaluateUtc && now >= _cooldownUntilUtc)
            {
                _increaseAllowed = true;
                _noGainCount = 0;
                _pulseIntervalMs = 200;
                _nextReevaluateUtc = now.AddSeconds(30);
            }

            EvaluateCapacity(now, gain, previousBest, requiredGain);
        }

        private void EvaluateCapacity(DateTime now, double gain, double previousBest, double requiredGain)
        {
            // F-07：容量相关字段快照，避免与 ExpandCapacity/DowngradeCapacity 竞争。
            int capacityIndex, capacity, bestTarget, target;
            lock (_sync)
            {
                capacityIndex = _capacityIndex;
                capacity = _capacity;
                bestTarget = _bestTarget;
                target = Volatile.Read(ref _target);
            }

            if (capacityIndex >= _capacities.Count - 1) return;
            if (!_increaseAllowed) return;
            if (now < _nextCapacityEvalUtc) return;
            if (target < capacity * 0.9 && _current < capacity * 0.9) return;

            var latestRate = LatestRecentRate();
            var newEff = latestRate / Math.Max(1, target);
            var oldEff = _bestRate / Math.Max(1, bestTarget);
            var efficiencyOk = oldEff <= 0 || newEff >= oldEff * 0.7;

            if (gain >= requiredGain && previousBest > 0 && efficiencyOk)
            {
                _evalCount++;
                if (_evalCount >= 2)
                {
                    ExpandCapacity();
                }
            }
            else
            {
                _evalCount = 0;
                _increaseAllowed = false;
                SetTarget(bestTarget);
                _nextCapacityEvalUtc = now.AddSeconds(7);
                _nextReevaluateUtc = now.AddSeconds(7);
            }
        }

        private void ExpandCapacity()
        {
            // F-07：容量阶梯推进在 _sync 内完成，防止并发扩展导致容量翻倍。
            lock (_sync)
            {
                if (_capacityIndex >= _capacities.Count - 1) return;
                _capacity = _capacities[++_capacityIndex];
                _evalCount = 0;
                _pulseIntervalMs = 200;
                _increaseAllowed = true;
            }
            Logger.Log($"Adaptive capacity expanded to {Capacity}");
        }

        private void DowngradeCapacity(DateTime now)
        {
            int bestTarget, capacity;
            lock (_sync)
            {
                if (_capacityIndex <= 0) return;
                _capacityIndex--;
                _capacity = _capacities[_capacityIndex];
                _evalCount = 0;
                _declineCount = 0;
                _bestTarget = Math.Min(_bestTarget, _capacity);
                bestTarget = _bestTarget;
                capacity = _capacity;
            }

            _increaseAllowed = false;
            SetTarget(Math.Min(bestTarget, capacity));
            _cooldownUntilUtc = now.AddSeconds(20);
            _nextReevaluateUtc = now.AddSeconds(30);
            _nextCapacityEvalUtc = now.AddSeconds(20);
        }

        private double ComputeCv()
        {
            // F-07：在锁内取快照，避免与 Observe 的入队/出队并发。
            double[] values;
            lock (_sync) { values = _recentRates.ToArray(); }

            if (values.Length < 3) return 0;
            var mean = values.Average();
            if (mean <= 0) return 0;
            var variance = values.Average(x => (x - mean) * (x - mean));
            return Math.Sqrt(variance) / mean;
        }

        /// <summary>
        /// F-07：读取最近一次速率样本，必须加锁。
        /// </summary>
        private double LatestRecentRate()
        {
            lock (_sync) { return _recentRates.Count > 0 ? _recentRates.Last() : 0; }
        }

        private void ReportActiveLocked(bool force = false)
        {
            var now = DateTime.UtcNow;
            if (_lastReported == _current || (!force && (now - _lastReportUtc).TotalMilliseconds < 200)) return;
            _lastReported = _current;
            _lastReportUtc = now;
            _onActive?.Invoke(_current);
        }
    }

    internal static (int Download, int Upload) SplitAdaptiveStartThreads(int startThreads, int adaptiveMaxBase)
    {
        var max = Math.Max(2, adaptiveMaxBase);
        var total = Math.Clamp(startThreads, 2, max);
        var download = Math.Max(1, total / 2);
        var upload = Math.Max(1, total - download);
        return (download, upload);
    }
}
