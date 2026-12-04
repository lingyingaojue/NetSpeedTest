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
        private int _workerSeq = -1;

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
            _body = body;
            _workerCts = CancellationTokenSource.CreateLinkedTokenSource(global);
            StartWorkerBatch(_capacity);
            _pulseTask = Task.Run(() => PulseLoopAsync(_workerCts.Token));
        }

        public void Stop()
        {
            try { _workerCts?.Cancel(); } catch { }
        }

        public async Task WaitAsync()
        {
            if (_pulseTask != null)
            {
                try { await _pulseTask; } catch { }
            }

            Task[] snapshot;
            lock (_sync) { snapshot = _workers.ToArray(); }
            if (snapshot.Length > 0)
            {
                try { await Task.WhenAll(snapshot); } catch { }
            }
        }

        private void StartWorkerBatch(int count)
        {
            var token = _workerCts?.Token ?? CancellationToken.None;
            for (var i = 0; i < count; i++)
            {
                var workerId = Interlocked.Increment(ref _workerSeq);
                var task = Task.Run(() => WorkerLoopAsync(workerId, token));
                lock (_sync) { _workers.Add(task); }
            }
        }

        private async Task WorkerLoopAsync(int workerId, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                int slot;
                try { slot = await AcquireAsync(ct); }
                catch (OperationCanceledException) { break; }

                var slotCts = CreateSlotCancellation(slot, ct);
                try
                {
                    if (_body != null) await _body(workerId, slotCts.Token);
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
                    slotCts.Dispose();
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
                lock (_sync)
                {
                    if (_current < _target)
                    {
                        var slot = _freeSlots.Dequeue();
                        _current++;
                        if (_current > _peak) _peak = _current;
                        _slotCancel[slot] = new CancellationTokenSource();
                        ReportActiveLocked();
                        return slot;
                    }
                }
                await _wake.WaitAsync(ct);
            }
        }

        public CancellationTokenSource CreateSlotCancellation(int slot, CancellationToken global)
        {
            lock (_sync)
            {
                _slotCancel[slot] ??= new CancellationTokenSource();
                return CancellationTokenSource.CreateLinkedTokenSource(global, _slotCancel[slot]!.Token);
            }
        }

        public void Release(int slot)
        {
            lock (_sync)
            {
                if (_current <= 0) return;
                _current--;
                _freeSlots.Enqueue(slot);
                var old = _slotCancel[slot];
                _slotCancel[slot] = null;
                try { old?.Dispose(); } catch { }
                ReportActiveLocked();
                try { _wake.Release(); } catch (SemaphoreFullException) { }
            }
        }

        public void SetTarget(int target)
        {
            List<int>? trimSlots = null;
            var wakeCount = 0;
            lock (_sync)
            {
                // F-07：容量与目标必须在同一临界区内读取，保证裁剪决策自洽。
                _target = Math.Clamp(target, 1, _capacity);
                if (_target > _current) wakeCount = _target - _current;
                else if (_target < _current)
                {
                    var busy = new List<int>();
                    for (var i = 0; i < _slotCancel.Length; i++)
                        if (_slotCancel[i] != null) busy.Add(i);
                    trimSlots = busy.OrderByDescending(x => x).Take(_current - _target).ToList();
                }
            }

            if (wakeCount > 0)
            {
                try { _wake.Release(wakeCount); } catch (SemaphoreFullException) { }
            }

            if (trimSlots != null && trimSlots.Count > 0)
            {
                _ = TrimSlotsAsync(trimSlots);
            }
        }

        private async Task TrimSlotsAsync(List<int> slots)
        {
            for (var i = 0; i < slots.Count; i++)
            {
                CancelSlot(slots[i]);
                if ((i + 1) % 8 == 0 && i + 1 < slots.Count)
                {
                    await Task.Delay(200);
                }
            }
        }

        private void CancelSlot(int slot)
        {
            lock (_sync)
            {
                var cts = _slotCancel[slot];
                if (cts != null)
                {
                    try { cts.Cancel(); } catch { }
                }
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
            var newWorkers = 0;
            lock (_sync)
            {
                if (_capacityIndex < _capacities.Count - 1)
                {
                    var oldCapacity = _capacity;
                    _capacityIndex++;
                    _capacity = _capacities[_capacityIndex];
                    _evalCount = 0;
                    _pulseIntervalMs = 200;
                    _increaseAllowed = true;
                    newWorkers = _capacity - oldCapacity;
                }
            }

            // 在锁外启动 worker，避免在持锁期间调度任务。
            if (newWorkers <= 0) return;
            StartWorkerBatch(newWorkers);
            Logger.Log($"Adaptive capacity expanded to {Volatile.Read(ref _capacity)} (+{newWorkers} workers)");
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

        private void ReportActiveLocked()
        {
            var now = DateTime.UtcNow;
            if (_lastReported == _current || (now - _lastReportUtc).TotalMilliseconds < 200) return;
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
