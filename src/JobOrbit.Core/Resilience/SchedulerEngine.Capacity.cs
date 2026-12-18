using System.Diagnostics.Metrics;

namespace JobOrbit;

/// <summary>节点就绪检查与面板共用的轻量摘要，不包含业务标识、参数或连接信息。</summary>
public sealed record SchedulerHealth(string State, int Active, int Pending, int Running, int Delayed, int Retrying,
    int PendingLimit, int ReservationLimit, int ReservedPending, int CommandDepth, long Rejected, string? LastRejection,
    long OldestWaitSeconds, int? MemoryKeys, int MemoryKeyLimit, int Restored, int ColdReservations, double LastCommitMs);

/// <summary>与引擎单写者共用接单计数。宿主探针只读原子发布的计数，不等调度邮箱或数据库。</summary>
public sealed partial class SchedulerEngine
{
    private static readonly Counter<long> Rejections = SchedulerTelemetry.Meter.CreateCounter<long>("scheduler.admission.rejected");
    private static readonly Histogram<double> CommitDuration = SchedulerTelemetry.Meter.CreateHistogram<double>("scheduler.storage.commit", "ms");
    private readonly Dictionary<(TriggerKind Kind, string Key), HashSet<Guid>> _subscriptions = [];
    // 就绪时间可按重试和改期回退，不能直接用队头创建时间估算积压。
    private readonly SortedSet<(long At, Guid Id)> _pendingAge = [];
    private readonly MinHeapTimerQueue _reservationTimers = new();
    private volatile string _phase = "Starting";
    private volatile int _observedActive, _observedPending, _observedRunning, _restored, _coldCount;
    private long _oldestTicks, _rejected;
    private double _commitMs;
    private string? _lastRejection;
    private bool _budgetBlocked;
    private bool KeyBudgetReached => KeyLimitHit(0);

    // 限制新键总量，批内跳过的执行也会写去重凭据。完成父任务只释放并发名额，不释放去重键。
    private bool KeyLimitHit(int newKeys) => _options.MemoryKeyLimit > 0 &&
        _store is MemorySchedulerStore memory && (long)memory.KeyCount + newKeys >= _options.MemoryKeyLimit;
    private readonly HashSet<string> _critical = new(StringComparer.Ordinal);

    /// <summary>读取最近一轮已提交的状态。适合 HTTP 探针，调度器故障时也能返回。</summary>
    /// <returns>当前实例健康摘要。</returns>
    public SchedulerHealth ReadHealth()
    {
        return new(_faulted ? "Faulted" : _closing ? "Stopping" : KeyBudgetReached ? "Limited" : (_store as IRecoveryPages)?.StorageState ?? _phase, _observedActive, _observedPending,
            _observedRunning, _delayedCount, _retryCount, _limits.PendingLimit, _options.ReservationLimit,
            _options.ReservedPending, _mailbox.Reader.Count, Interlocked.Read(ref _rejected), _lastRejection,
            OldestWait(),
            (_store as MemorySchedulerStore)?.KeyCount, _options.MemoryKeyLimit, _restored, _coldCount, Volatile.Read(ref _commitMs));
    }

    // 静态 Meter 持有回调会让宿主中的旧引擎无法释放，因此计量器随本次运行结束释放。
    private Meter ObserveHealth()
    {
        var metrics = new Meter(SchedulerTelemetry.Name, "1.0.0");
        metrics.CreateObservableGauge("scheduler.queue.pending", () => _observedPending);
        metrics.CreateObservableGauge("scheduler.queue.oldest", () => OldestWait(), "s");
        metrics.CreateObservableGauge("scheduler.reservations.waiting", () => _delayedCount);
        metrics.CreateObservableGauge("scheduler.recovery.loaded", () => _restored);
        metrics.CreateObservableGauge("scheduler.recovery.cold", () => _coldCount);
        return metrics;
    }

    private long OldestWait()
    {
        var ticks = Interlocked.Read(ref _oldestTicks);
        return ticks == 0 ? 0 : Math.Max(0, (Now.UtcTicks - ticks) / TimeSpan.TicksPerSecond);
    }

    private void ObserveQueues()
    {
        _observedPending = _pendingNodes.Count;
        _observedRunning = _running.Count;
        _observedActive = _active.Count;
        Interlocked.Exchange(ref _oldestTicks, _pendingAge.Min.At);
    }

    // 关键名额按所有关键组共享。总上限覆盖重试和休眠记录，已接单的状态转换不二次扣减。
    private string? AdmissionIssue(JobRecord job, int reserved = 0, bool reservation = false)
    {
        if (KeyLimitHit(Math.Max(reserved, 0))) return "memory_keys";
        if (reservation && _options.ReservationLimit > 0 && _delayedCount >= _options.ReservationLimit)
            return "reservation_full";
        if (_limits.PendingLimit == 0) return null;
        var used = (long)_active.Count + reserved;
        if (used >= _limits.PendingLimit) return "queue_full";
        return _options.ReservedPending > 0 && (reservation || !_critical.Contains(job.Definition.Group))
            && used >= _limits.PendingLimit - _options.ReservedPending ? "reserved" : null;
    }

    private void CountRejection(string reason)
    {
        _lastRejection = reason;
        Interlocked.Increment(ref _rejected);
        Changes.Publish(static (batch, access) => batch.HealthChanged |= access.Global);
        Rejections.Add(1, new KeyValuePair<string, object?>("reason", reason));
    }

    private SchedulerValidationException Refused(string issue)
    {
        CountRejection(issue);
        return new(issue switch
        {
            "event_limit" => "内存事件回执预算用尽，请配置持久化存储。",
            "memory_keys" => "内存去重键预算已用尽，请检查保留策略。",
            "reservation_full" => "延迟预约容量不足。",
            "reserved" => "剩余名额已预留给关键任务。",
            _ => "队列容量不足。"
        }) { Code = issue, RetryAfterSeconds = issue is "memory_keys" or "event_limit" ? null : 5 };
    }

    // 只在订阅关系发生变化时移动索引，更新触发次数不能改变同一事件的匹配顺序。
    private void IndexSubscription(TriggerRecord rule, TriggerRecord? old)
    {
        static (TriggerKind Kind, string Key)? Key(TriggerRecord? t) =>
            t is { Status: TriggerStatus.Active, Definition.Kind: TriggerKind.Event or TriggerKind.AfterSuccess }
            ? (t.Definition.Kind, t.Definition.EventKey!) : null;
        var previous = Key(old);
        var next = Key(rule);
        if (previous == next) return;
        if (previous is { } before && _subscriptions.TryGetValue(before, out var prior))
        {
            prior.Remove(rule.Id);
            if (prior.Count == 0) _subscriptions.Remove(before);
        }
        if (next is not { } after) return;
        if (!_subscriptions.TryGetValue(after, out var ids)) _subscriptions[after] = ids = [];
        ids.Add(rule.Id);
    }

    private IEnumerable<TriggerRecord> MatchingRules(TriggerKind kind, string key, DateTimeOffset now)
    {
        if (!_subscriptions.TryGetValue((kind, key), out var ids)) yield break;
        foreach (var id in ids)
        {
            var rule = _triggers[id];
            if (Eligible(rule) && CanFire(rule, now)) yield return rule;
        }
    }
}
