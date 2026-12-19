using System.Collections.Immutable;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace JobOrbit;

/// <summary>所有可变调度状态仅由本事件循环拥有。Worker 从不直接修改队列或持久化。</summary>
public sealed partial class SchedulerEngine : BackgroundService, IScheduler
{
    // 引擎与管理 API 共享通知源，未启用管理端时没有订阅者或后台服务。
    internal SchedulerChanges Changes { get; } = new();
    // 仅由内置面板在映射路由时设置，面板必须能在调度启动之前展示进度。
    internal SchedulerInitialization? Initialization { get; set; }
    private JobOrbitWorkLog WorkLog => _registry.WorkLog;
    private readonly SchedulerAlerts _alerts;
    private readonly HttpExecutionPayload? _httpPayload;
    private readonly ISchedulerStore _store;
    private readonly SchedulerOptions _options;
    private readonly TimeProvider _clock;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SchedulerEngine> _log;
    private readonly JobRegistry _registry;
    private readonly TriggerCalculator _calculator;
    private readonly Channel<ICommand> _mailbox;
    private readonly Channel<WorkItem> _work;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool _faulted;
    private readonly Dictionary<Guid, JobRecord> _jobs = new();
    private readonly Dictionary<string, Guid> _jobKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, TriggerRecord> _triggers = new();
    private readonly Dictionary<Guid, ExecutionRecord> _active = new();
    private readonly Dictionary<Guid, RunningSlot> _running = new();
    private readonly Dictionary<Guid, LinkedList<Guid>> _pending = new();
    private readonly Dictionary<Guid, LinkedListNode<Guid>> _pendingNodes = new();
    private readonly LinkedList<Guid> _readyJobs = new();
    private readonly Dictionary<Guid, long> _readySince = new();
    private readonly Dictionary<Guid, int> _runningByJob = new();
    private readonly Dictionary<Guid, int> _activeByJob = new();
    // 补跑只需检查同批未结束的成员，不能让普通预约数量决定一次派发的开销。
    private readonly Dictionary<(Guid Job, Guid Batch), HashSet<Guid>> _batchMembers = new();
    private readonly Dictionary<Guid, HashSet<Guid>> _triggersByJob = new();
    private readonly ISchedulerTimerQueue _heap;
    private CancellationToken _stop;
    private DateTimeOffset Now => _clock.GetUtcNow().ToUniversalTime();

    public SchedulerEngine(ISchedulerStore store, SchedulerOptions options, TimeProvider clock,
        IServiceScopeFactory scopes, ILogger<SchedulerEngine> log, JobRegistry registry,
        IEnumerable<ICustomTriggerRule> customRules, ISchedulerTimerQueue timerQueue, SchedulerAlerts alerts,
        Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? dataProtection = null)
    {
        options.Validate();
        _critical.UnionWith(options.CriticalGroups);
        if (store is IRecoveryPages pages) pages.RetiredKeyDays = options.RetiredKeyDays;
        if (store is MemorySchedulerStore memory)
        {
            memory.Clock = clock;
            memory.RetiredKeyDays = options.RetiredKeyDays;
        }
        _maintenanceZone = TimeZoneInfo.FindSystemTimeZoneById(options.MaintenanceTimeZone);
        _maintenanceDefaults = HostRetention(options);
        _policyDefaults = _policy = HostPolicy(options);
        _defaults = _limits = new(options.PendingLimit, options.DispatchesPerSecond, options.PauseAfterFailures,
            options.DrainTimeoutSeconds, options.SkipOnOverflow);
        (_store, _options, _clock, _scopes, _log, _registry) = (store, options, clock, scopes, log, registry);
        // 历史版本回滚需要解密旧配置，保护用途不能跟随程序集名称变化。
        _configKeys = dataProtection?.CreateProtector("EventScheduler.Management.v1");
        _freeReserved = ReservedWorkers = options.WorkerGroups.Values.Sum(group => group.ReservedWorkers);
        _calculator = new(customRules);
        _heap = timerQueue;
        _alerts = alerts;
        if (registry.Contains("http") && registry.GetHandler("http") == typeof(HttpJob))
            _httpPayload = new(dataProtection ?? throw new InvalidOperationException("内置 HTTP 处理器需要数据保护服务。"));
        _mailbox = Channel.CreateBounded<ICommand>(new BoundedChannelOptions(options.CommandCapacity)
        { SingleReader = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
        _work = Channel.CreateBounded<WorkItem>(new BoundedChannelOptions(options.MaxWorkers)
        { SingleWriter = true, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
    }

    private interface ICommand
    {
        ValueTask RunAsync(SchedulerEngine engine);
        void Fail(Exception ex);
    }
    private sealed class Command<T>(Func<SchedulerEngine, ValueTask<T>> action) : ICommand
    {
        // 命令通过 Channel 跨越请求上下文，显式携带经过验证的授权快照，执行后恢复。
        private readonly SchedulerAccess? _caller = SchedulerAccess.Current;
        public TaskCompletionSource<T> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ValueTask RunAsync(SchedulerEngine engine)
        {
            using var scope = SchedulerAccess.Enter(_caller);
            try { Completion.TrySetResult(await action(engine)); }
            catch (SchedulerAccessDeniedException ex) { Completion.TrySetException(ex); }
            catch (SchedulerValidationException ex) { Completion.TrySetException(ex); }
            catch (Exception ex) { Completion.TrySetException(ex); throw; }
        }
        public void Fail(Exception ex) => Completion.TrySetException(ex);
    }
    private sealed record Completed(WorkItem Item, AttemptOutcome Outcome, string? Error, DateTimeOffset At, bool CanRetry,
        string? FailureKind, int? HttpStatusCode, string? TraceId, string? StackTrace, TimeSpan? RetryAfter) : ICommand
    {
        public async ValueTask RunAsync(SchedulerEngine engine) => await engine.CompleteAsync(this);
        public void Fail(Exception ex) { }
    }
    private sealed record WorkItem(ExecutionRecord Execution, CancellationToken CancelToken, JobJournal Journal);
    private sealed class RunningSlot(CancellationTokenSource source, JobJournal journal)
    {
        public CancellationTokenSource Source { get; } = source;
        public JobJournal Journal { get; } = journal;
        public Task? CancelTask { get; set; }
    }
    private async Task<T> SendAsync<T>(Func<SchedulerEngine, ValueTask<T>> action, CancellationToken ct, bool settleMaintenance = false)
    {
        if (_faulted) throw new SchedulerValidationException("JobOrbit 已停止调度，请检查工作日志并恢复服务。") { Code = "unavailable" };
        // 维护已取得运行槽时，结算命令必须在重连后继续排队，否则会永远占住运行槽。
        if (!settleMaintenance && _store is IRecoveryPages { StorageState: "Reconnecting" })
            throw new SchedulerValidationException("调度存储正在重新连接。") { Code = "unavailable", RetryAfterSeconds = 5 };
        if (_closing) throw new SchedulerValidationException("调度器正在停机，已停止接单。");
        // 宿主的其他服务可能在开始监听前调用 IScheduler，此时不能无限等待浏览器发出首装命令。
        while (!_ready.Task.IsCompleted && Initialization is { } setup)
        {
            var (steps, changed) = setup.Read();
            if (steps[^1].State is "pending" or "retry" or "failed")
                throw new SchedulerValidationException("调度器尚未就绪，请先在管理面板完成初始化。");
            await Task.WhenAny(changed, _ready.Task).WaitAsync(ct);
        }
        await _ready.Task.WaitAsync(ct);
        if (_closing) throw new SchedulerValidationException("调度器正在停机，已停止接单。");
        var command = new Command<T>(action);
        await _mailbox.Writer.WriteAsync(command, ct);
        // 一旦进入邮箱，取消仅取消调用方等待，不撤销可能已经提交的操作。
        return await command.Completion.Task.WaitAsync(ct);
    }

    // .NET 10 ExecuteAsync 整体在后台线程运行；显式等待初始化完成，避免 API 提前就绪。
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        WorkLog.Connect(_log);
        WorkLog.Write("启动", $"调度引擎启动，处理器 {_registry.Keys.Count} 个，存储 {_store.GetType().Name}，计时队列 {_heap.GetType().Name}");
        await base.StartAsync(cancellationToken);
        if (Initialization != null || !_options.WaitForStartup) return;
        try { await _ready.Task.WaitAsync(cancellationToken); }
        catch { await base.StopAsync(cancellationToken); throw; }
    }

    // 打开存储前没有载入引擎状态，独占连接打开失败可在修复环境后由管理员主动重试。
    private async Task<StoreSnapshot> OpenStorageAsync(CancellationToken ct)
    {
        // Worker 同样需要记录迁移版本，但没有浏览器负责启动和重试，遇到存储错误必须遵循原有的启动失败语义。
        var progress = Initialization ?? new SchedulerInitialization(true, static () => { });
        progress.StorageLog = WorkLog;
        var attempt = 0;
        while (true)
        {
            if (progress.Latest.State == "pending") WorkLog.Checkpoint("pending");
            await progress.WaitAsync(ct);
            var started = Stopwatch.GetTimestamp();
            WorkLog.Write("存储", $"第 {++attempt} 次打开 {_store.GetType().Name}");
            try
            {
                if (_store is not IInitializingStore)
                    progress.Report(20, _store is MemorySchedulerStore ? "初始化内存存储" : "打开自定义存储");
                var snapshot = _store is IInitializingStore source
                    ? await source.OpenAsync(progress, ct) : await _store.OpenAsync(ct);
                var recovery = CompactReservations ? "未完成执行将在恢复阶段分批读取" : $"未完成执行 {snapshot.ActiveExecutions.Count} 条";
                WorkLog.Write("存储", $"存储已打开，任务 {snapshot.Jobs.Count} 个，触发器 {snapshot.Triggers.Count} 个，工作流 {snapshot.Workflows?.Count ?? 0} 个，{recovery}", started);
                return snapshot;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                WorkLog.Write("存储", $"存储初始化失败（{ex.GetType().Name}），请检查连接、权限、版本和调度锁", started, LogLevel.Error);
                if (Initialization == null || _store is not IInitializingStore) throw;
                WorkLog.Checkpoint("retry");
                progress.Retry();
            }
        }
    }

    /// <summary>隔离调度故障。存储状态不确定时绝不继续派发，也不修改宿主的后台异常策略。</summary>
    /// <param name="stoppingToken">宿主停机令牌。</param><returns>本次调度器生命周期。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await RunEngineAsync(stoppingToken); }
        catch (Exception ex)
        {
            // 包括 Worker 退出和自定义存储释放异常。启动时要求同步校验的 Worker 仍通过 _ready 感知失败。
            _faulted = true;
            _ready.TrySetException(ex);
            _log.LogCritical(ex, "JobOrbit stopped. Other hosted services remain active.");
        }
    }

    private async Task RunEngineAsync(CancellationToken stoppingToken)
    {
        _stop = stoppingToken;
        Task[] workers = [];
        var stopped = new InvalidOperationException("Scheduler is stopped.");
        try
        {
            using var mask = ExecutionRedaction.Enter(_options.SensitiveFields);
            using var monitoring = ObserveHealth();
            var snapshot = await OpenStorageAsync(_stop);
            _phase = "Recovering";
            var restoreStarted = Stopwatch.GetTimestamp();
            Initialization?.Report(76, "存储已就绪，恢复调度策略、工作流与任务");
            _console = (_store as IConsoleStore)?.SavedConsole ?? ConsoleState.Empty;
            ApplyLimits();
            ScheduleMaintenance();
            WorkLog.Write("恢复", $"实时执行日志已启用，当前节点内存保留 {_policy.ExecutionLogCapacity} 条");
            WorkLog.Write("恢复", $"调度策略已加载，任务派发 {(_policy.DispatchEnabled ? "开启" : "关闭")}，自动清理 {(_nextMaintenance == null ? "关闭" : "开启")}，通知渠道 {_options.Channels.Length} 个");
            foreach (var flow in snapshot.Workflows ?? []) ApplyWorkflow(flow);
            foreach (var j in snapshot.Jobs) ApplyJob(j);
            if (_alerts.HasWatch && _store is IJobStatisticsStore statistics)
                _alerts.RestoreSuccess(await statistics.StatisticsAsync(DateTimeOffset.MinValue, Now, _stop));
            if (_store is IManagementHistory management)
                foreach (var channel in _options.Channels)
                {
                    var switches = await management.ReadManagementAsync(new(Target: channel.ChannelId, Action: "渠道开关"), _stop);
                    channel.Suspended = switches.FirstOrDefault()?.Reason == "暂停";
                }
            foreach (var t in snapshot.Triggers) ApplyTrigger(t);
            WorkLog.Write("恢复", $"任务与规则已加载，待调度队列使用 {_heap.GetType().Name}", restoreStarted);
            foreach (var key in _jobs.Values.Where(j => j.Status == JobStatus.Active && !_registry.Contains(j.Definition.HandlerKey))
                         .Select(j => j.Definition.HandlerKey).Distinct(StringComparer.Ordinal))
                WorkLog.Write("注册", $"已启用的任务引用了未注册处理器 {key}，请检查程序集或处理器标识", level: LogLevel.Warning);
            Initialization?.Report(85, "校验处理器并登记初始任务");
            await InitializeStartupJobsAsync();
            Initialization?.Report(92, "恢复未完成的执行记录，启动调度引擎");
            var recoverStarted = Stopwatch.GetTimestamp();
            var interrupted = _store is IRecoveryPages { CompactReservations: true } pages
                ? await RestorePagesAsync(pages) : await RestoreExecutionsAsync(snapshot.ActiveExecutions);
            // 长寿命调度循环不持有开库时的集合，尤其不能一直引用已完成的初始执行快照。
            snapshot = null!;
            WorkLog.Write("恢复", $"已处理上次中断的运行 {interrupted} 条，当前未完成 {_active.Count} 条", recoverStarted);
            await ResumeDeliveryAsync(true);
            Initialization?.Installed();
            // 在发布就绪信号之前一并提交首装登录与初始化操作，保证首次打开审计页即可查到。
            if (Initialization != null) await FlushIdentityEventsAsync();
            workers = Enumerable.Range(0, _options.MaxWorkers).Select(_ => WorkerAsync(_stop)).ToArray();
            WorkLog.Write("就绪", $"调度引擎就绪，Worker {workers.Length} 个，任务 {_jobs.Count} 个，触发器 {_triggers.Count} 个，未完成 {_active.Count} 条");
            WorkLog.Checkpoint("ready");
            ObserveQueues();
            _phase = "Ready";
            _ready.TrySetResult();
            Initialization?.Ready();
            var owner = _store as ISchedulerOwnership;
            var interval = TimeSpan.FromSeconds(owner?.HeartbeatSeconds ?? 0);
            var pulse = interval > TimeSpan.Zero ? Now + interval : DateTimeOffset.MaxValue;
            var watchAt = DateTimeOffset.MinValue;
            while (!_stop.IsCancellationRequested)
            {
                if (Now >= pulse)
                {
                    await owner!.HeartbeatAsync(_stop);
                    pulse = Now + interval;
                }
                for (var i = 0; i < _policy.CommandBatchSize && _mailbox.Reader.TryRead(out var cmd); i++)
                    await cmd.RunAsync(this);
                // 停机阶段只处理已受理队列和完成回执，不再激活新的定时触发与休眠重试。
                for (var i = 0; !_closing && i < _policy.DueBatchSize; i++)
                {
                    if (!TryPeek(out var item, out var at) || at > Now) break;
                    (item.Delayed && _options.ReservationReadyLimit > 0 ? _reservationTimers : _heap).TryDequeue(out _);
                    if (item.Delayed) await ActivateDelayedAsync(await FullRecordAsync(_active[item.Id]));
                    else if (item.Retry) await ActivateRetryAsync(_active[item.Id]);
                    else if (_triggers[item.Id] is { Status: TriggerStatus.Paused } paused)
                        await CommitAsync(new(Triggers: [paused with { Status = TriggerStatus.Active, ResumeAtUtc = null, Version = paused.Version + 1 }]));
                    else await FireAsync(_triggers[item.Id]);
                }
                if (!_closing && _eventWake <= Now) await ResumeDeliveryAsync(false);
                await DispatchAsync();
                if (_options.MemoryKeyLimit > 0 && _store is MemorySchedulerStore memory)
                    _alerts.Health(null, "内存去重键已使用至少 90%", (long)memory.KeyCount * 10 >= (long)_options.MemoryKeyLimit * 9, Now);
                if (_policy.AlertQueueThreshold > 0)
                    _alerts.Health(null, "等待队列积压", _pendingNodes.Count >= _policy.AlertQueueThreshold, Now);
                // 无成功告警按分钟配置，不能让高频调度或管理请求反复遍历所有任务。
                if (_alerts.HasWatch && Now >= watchAt)
                {
                    var at = Now;
                    _alerts.Watch(_jobs.Values, at);
                    watchAt = at.AddMinutes(1);
                }
                var alerts = _alerts.Drain();
                if (alerts.Length > 0 && _store is IManagementHistory) await CommitAsync(new(Entries: alerts));
                ObserveQueues();
                CompactHeap();
                if (_mailbox.Reader.TryPeek(out _)) continue;
                // 派发暂停时待执行项需保留到下次恢复，不让优雅停机白等整个宽限期。
                if (_closing && _running.Count == 0 && (_pendingNodes.Count == 0 || !_policy.DispatchEnabled)) _drained.TrySetResult();
                var next = !_closing && TryPeek(out _, out var due) ? due : DateTimeOffset.MaxValue;
                if (_rateWakeAt is { } wake && wake < next) next = wake;
                if (pulse < next) next = pulse;
                if (!_closing && _eventWake is { } eventAt && eventAt < next) next = eventAt;
                if (_alerts.HasWatch && next > watchAt) next = watchAt;
                if (next == DateTimeOffset.MaxValue)
                {
                    if (!await _mailbox.Reader.WaitToReadAsync(_stop)) break;
                    continue;
                }
                await WaitAsync(next);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            if (!_ready.Task.IsCompleted)
            {
                WorkLog.Write("启动", "宿主已请求停止，本次启动已取消", level: LogLevel.Warning);
                WorkLog.Checkpoint("cancelled");
            }
        }
        catch (Exception ex) when (!_ready.Task.IsCompleted)
        {
            _faulted = true;
            WorkLog.Write("启动", $"启动失败（{ex.GetType().Name}），未开放任务派发", level: LogLevel.Error);
            WorkLog.Checkpoint("failed");
            // 内置模式保留登录和进度端点用于排障，Worker 和宿主认证模式向调用方传播原始错误。
            Initialization?.Failed();
            _ready.TrySetException(ex);
        }
        catch (Exception ex)
        {
            _faulted = true;
            WorkLog.Write("运行", $"调度已停止（{ex.GetType().Name}），请检查存储与节点状态后重启恢复", level: LogLevel.Critical);
            WorkLog.Checkpoint("failed");
            _log.LogCritical(ex, "JobOrbit stopped on uncertain state. Recover from persistent storage before resuming.");
        }
        finally
        {
            _drained.TrySetResult();
            _ready.TrySetException(stopped);
            _mailbox.Writer.TryComplete();
            while (_mailbox.Reader.TryRead(out var cmd)) cmd.Fail(stopped);
            _work.Writer.TryComplete();
            foreach (var slot in _running.Values) RequestCancel(slot);
            try { await Task.WhenAll(workers); }
            finally
            {
                foreach (var slot in _running.Values) _ = DisposeSlotAsync(slot);
                await _store.DisposeAsync();
            }
        }
    }
    // MySQL 的恢复索引已有创建时间和 ID 顺序，不重复排序。第三方存储乱序时保留原有 FIFO 语义。
    private async Task<int> RestoreExecutionsAsync(IReadOnlyList<ExecutionRecord> rows)
    {
        IEnumerable<ExecutionRecord> ordered = rows;
        for (var i = 1; i < rows.Count; i++)
        {
            var a = rows[i - 1];
            var b = rows[i];
            if (a.CreatedAtUtc < b.CreatedAtUtc || a.CreatedAtUtc == b.CreatedAtUtc && a.Id.CompareTo(b.Id) <= 0)
                continue;
            ordered = rows.OrderBy(e => e.CreatedAtUtc).ThenBy(e => e.Id);
            break;
        }
        var interrupted = new List<ExecutionRecord>();
        var loaded = 0;
        foreach (var row in ordered)
        {
            _restored++;
            if (++loaded % 1024 == 0)
            {
                _stop.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            ApplyExecution(row);
            if (row.Status == ExecutionStatus.Running) interrupted.Add(row);
        }
        // 所有活动记录纳入并发和批次计数后，再逐项恢复上一次被中断的执行。
        foreach (var row in interrupted) await RecoverRunningAsync(row);
        return interrupted.Count;
    }

    private async Task WaitAsync(DateTimeOffset due)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop);
        var start = Now;
        var delay = due - start;
        if (delay <= TimeSpan.Zero) return;
        var timer = Task.Delay(delay > _options.MaxClockWait ? _options.MaxClockWait : delay, _clock, cts.Token);
        var change = _mailbox.Reader.WaitToReadAsync(cts.Token).AsTask();
        try
        {
            // 计算剩余时间到注册定时器的间隙，线程可能被挂起或测试时钟已推进。
            // 重新核对绝对期限，避免把已到期的派发再次推迟一整个窗口。
            var registered = Now;
            if (registered < due && registered - start < TimeSpan.FromMilliseconds(1))
                await await Task.WhenAny(timer, change);
        }
        finally
        {
            await cts.CancelAsync();
            await Task.WhenAll(timer, change).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private void EnqueueTimer(Guid id, long version, bool retry, DateTimeOffset at)
        => _heap.Enqueue(new(id, version, retry, at));
    private bool Eligible(TriggerRecord t) => t.Status == TriggerStatus.Active && _jobs[t.JobId].Status == JobStatus.Active;
    // 暂停到期只恢复规则自身；父任务暂停时不触发执行。
    private DateTimeOffset? WakeAt(TriggerRecord t) => t.Status == TriggerStatus.Paused ? t.ResumeAtUtc : Eligible(t) ? t.NextAtUtc : null;
    private void EnqueueTrigger(TriggerRecord t)
    { if (WakeAt(t) is { } at) EnqueueTimer(t.Id, t.Version, false, at); }
    // 启动恢复、压缩堆和接收新执行共用同一绝对时间，避免重启重新计算延迟。
    private void EnqueueExecutionTimer(ExecutionRecord e)
    {
        if (e.Status == ExecutionStatus.Delayed)
            (_options.ReservationReadyLimit > 0 ? _reservationTimers : _heap)
                .Enqueue(new(e.Id, e.Version, false, e.ScheduledAtUtc) { Delayed = true });
        else if (e.Status == ExecutionStatus.RetryWaiting && e.NextRetryAtUtc is { } at)
            EnqueueTimer(e.Id, e.Version, true, at);
    }
    private bool TryPeek(out ScheduledTimer item, out DateTimeOffset at)
    {
        // 到期预约达到就绪预算时仍要允许普通规则、重试和恢复定时器前进。
        if (_budgetBlocked && !KeyBudgetReached)
        {
            // 预算恢复时用原游标重新登记规则，仅在跨过阈值后重建一次，按各自错过策略补偿。
            _budgetBlocked = false;
            _heap.Clear();
            _reservationTimers.Clear();
            foreach (var rule in _triggers.Values) EnqueueTrigger(rule);
            foreach (var row in _active.Values) EnqueueExecutionTimer(row);
        }
        var normal = PeekValid(_heap, out item, out at);
        if (_options.ReservationReadyLimit > 0 && _pendingNodes.Count < _options.ReservationReadyLimit &&
            PeekValid(_reservationTimers, out var delayed, out var due) && (!normal || due < at))
        {
            item = delayed;
            at = due;
            return true;
        }
        return normal;
    }

    private bool PeekValid(ISchedulerTimerQueue timers, out ScheduledTimer item, out DateTimeOffset at)
    {
        while (timers.TryPeek(out item))
        {
            bool valid = item switch
            {
                { Delayed: true } => _active.TryGetValue(item.Id, out var e) && e.Version == item.Version
                    && e.Status == ExecutionStatus.Delayed && e.ScheduledAtUtc == item.AtUtc,
                { Retry: true } => _active.TryGetValue(item.Id, out var e) && e.Version == item.Version
                    && e.Status == ExecutionStatus.RetryWaiting && e.NextRetryAtUtc == item.AtUtc,
                _ => _triggers.TryGetValue(item.Id, out var t) && t.Version == item.Version && WakeAt(t) == item.AtUtc
            };
            if (valid && !item.Retry && !item.Delayed && KeyBudgetReached)
            {
                // 暂时从内存定时堆移除此规则，保留持久化游标，避免每秒生成新的跳过记录。
                if (!_budgetBlocked) CountRejection("memory_keys");
                _budgetBlocked = true;
                valid = false;
            }
            if (valid) { at = item.AtUtc; return true; }
            timers.TryDequeue(out _);
        }
        at = default; return false;
    }
    private void CompactHeap()
    {
        if (_heap.Count + _reservationTimers.Count <= 2L * (_triggers.Count + _active.Count) + 128) return;
        _heap.Clear();
        _reservationTimers.Clear();
        foreach (var t in _triggers.Values) EnqueueTrigger(t);
        foreach (var e in _active.Values) EnqueueExecutionTimer(e);
    }
    private void ApplyJob(JobRecord j)
    {
        var old = _jobs.GetValueOrDefault(j.Id);
        if (old == null) _jobIds.Add(j.Id);
        IndexPlanJob(j, old);
        _jobCount += (j.Status == JobStatus.Deleted ? 0 : 1) - (old == null || old.Status == JobStatus.Deleted ? 0 : 1);
        if (j.Status == JobStatus.Active && _jobs.GetValueOrDefault(j.Id)?.Status == JobStatus.Paused) _failureStreaks.Remove(j.Id);
        _alerts.Configure(j);
        _jobs[j.Id] = j; _jobKeys[j.Definition.Key] = j.Id;
        if (j.Status == JobStatus.Active && _triggersByJob.TryGetValue(j.Id, out var ids))
            foreach (var id in ids) EnqueueTrigger(_triggers[id]);
        MarkReady(j.Id);
    }
    private void ApplyTrigger(TriggerRecord t)
    {
        var old = _triggers.GetValueOrDefault(t.Id);
        if (old == null) _ruleIds.Add(t.Id);
        IndexOnce(t, old);
        IndexSubscription(t, old);
        _triggerCount += (t.Status == TriggerStatus.Deleted ? 0 : 1) - (old == null || old.Status == TriggerStatus.Deleted ? 0 : 1);
        _triggers[t.Id] = t;
        if (!_triggersByJob.TryGetValue(t.JobId, out var ids)) _triggersByJob[t.JobId] = ids = [];
        ids.Add(t.Id);
        if (t.Status == TriggerStatus.Deleted) _calculator.Forget(t.Id);
        EnqueueTrigger(t);
    }
    private void ApplyExecution(ExecutionRecord e)
    {
        var existed = _active.TryGetValue(e.Id, out var previous);
        if (previous?.Status == ExecutionStatus.Running && e.Status != ExecutionStatus.Running) _lastWorkAt = Now;
        if (e.BatchId is { } batch && e.BatchLimit > 0)
        {
            var key = (e.JobId, batch);
            if (!e.IsTerminal && !existed)
            {
                if (!_batchMembers.TryGetValue(key, out var ids)) _batchMembers[key] = ids = [];
                ids.Add(e.Id);
            }
            else if (e.IsTerminal && _batchMembers.TryGetValue(key, out var remaining) &&
                remaining.Remove(e.Id) && remaining.Count == 0) _batchMembers.Remove(key);
        }
        if (previous?.Status == ExecutionStatus.Delayed || e.Status == ExecutionStatus.Delayed)
            IndexReservation(e, previous);
        if (e.Status != previous?.Status)
        {
            if (previous != null) TrackActive(previous, -1);
            if (!e.IsTerminal) TrackActive(e, 1);
        }
        if (previous?.Status == ExecutionStatus.Pending && _pendingNodes.Remove(e.Id, out var node))
        {
            _pendingAge.Remove(((previous.EnqueuedAtUtc ?? previous.CreatedAtUtc).UtcTicks, previous.Id));
            if (previous.Snapshot.Priority > 0) _prioritized--;
            var queue = _pending[e.JobId]; queue.Remove(node);
            if (queue.Count == 0) _pending.Remove(e.JobId);
        }
        // 预约占用全局未完成容量，但到期前不能让同任务的正常调度误判为忙。
        var wasBusy = existed && previous!.Status != ExecutionStatus.Delayed;
        var busy = !e.IsTerminal && e.Status != ExecutionStatus.Delayed;
        if (wasBusy != busy) ChangeCount(_activeByJob, e.JobId, busy ? 1 : -1);
        if (e.IsTerminal)
        {
            _active.Remove(e.Id);
            MarkReady(e.JobId);
            return;
        }
        // 只有提交已成功后才能丢弃预约正文。取详情、取消、改期与激活均按主键读取原始快照。
        _active[e.Id] = CompactReservations && e.Status == ExecutionStatus.Delayed && e.Snapshot.PayloadJson != null
            ? e with { Snapshot = e.Snapshot with { PayloadJson = null } } : e;
        if (e.Status == ExecutionStatus.Pending)
        {
            if (!_pending.TryGetValue(e.JobId, out var queue)) _pending[e.JobId] = queue = new();
            _pendingAge.Add(((e.EnqueuedAtUtc ?? e.CreatedAtUtc).UtcTicks, e.Id));
            if (e.Snapshot.Priority > 0) _prioritized++;
            _pendingNodes[e.Id] = queue.AddLast(e.Id);
            MarkReady(e.JobId);
        }
        EnqueueExecutionTimer(e);
    }
    private static void ChangeCount(Dictionary<Guid, int> counts, Guid id, int delta)
    {
        var n = counts.GetValueOrDefault(id) + delta;
        if (n == 0) counts.Remove(id); else counts[id] = n;
    }
    /// <summary>仅提取发生变化的运行日志。再次检查任务现有分组，迁组时不向旧订阅者泄露报告。</summary>
    /// <param name="ids">有日志变化的执行。</param><param name="ct">连接取消令牌。</param>
    /// <returns>仍在运行且可见的最新尝试快照。</returns>
    internal Task<ExecutionRecord[]> LiveReportsAsync(IEnumerable<Guid> ids, CancellationToken ct) =>
        SendAsync<ExecutionRecord[]>(s =>
        {
            var rows = new List<ExecutionRecord>();
            foreach (var id in ids)
                if (s._running.TryGetValue(id, out var slot) && s._active.TryGetValue(id, out var e) &&
                    Visible(s._jobs[e.JobId]) && SchedulerAccess.Current?.Contains(e.Snapshot.Group) == true)
                    rows.Add(e with { LiveReport = slot.Journal.Snapshot() });
            return ValueTask.FromResult(rows.ToArray());
        }, ct);

    private async Task CommitAsync(StoreChange change, long? restoredFrom = null)
    {
        change = CaptureChanges(change, restoredFrom);
        // 用户命令还可能生成配置版本等关联记录。只为同一操作人补充来源，后台事件不能借用请求身份。
        if (change.Entries is { Count: > 0 } audit && SchedulerAccess.Current is { Client: { } client } caller)
            change = change with { Entries = audit.Select(row => row.Actor == caller.Actor && row.Operation == null && row.Client == null
                ? row with { Client = client } : row).ToArray() };
        var started = Stopwatch.GetTimestamp();
        await _store.CommitAsync(change, _stop);
        _commitMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        CommitDuration.Record(_commitMs);
        if (change.Console is { } saved)
        {
            var previousState = _console;
            _console = saved;
            if (previousState.SettingsVersion != saved.SettingsVersion)
            {
                var priorCapacity = _policy.ExecutionLogCapacity;
                ApplyLimits();
                var view = SettingsView();
                var operations = OperationsView();
                Changes.Publish((batch, access) =>
                {
                    batch.Operations = operations;
                    batch.ExecutionLogResized |= priorCapacity != _policy.ExecutionLogCapacity;
                    if (access.Global && (access.Allows("admin") || access.Allows("audit"))) batch.Settings = view;
                });
            }
            if (previousState.GroupVersion != saved.GroupVersion)
                Changes.Publish((batch, access) => batch.Groups = DirectoryFor(access));
        }
        // 存储提交成功后才能通知界面。读取命令经同一邮箱串行执行，能看到本次提交的完整状态。
        if (change.Workflow != null)
        {
            ApplyWorkflow(change.Workflow);
            Changes.Publish((batch, access) =>
            {
                if (access.Global) batch.Workflows[change.Workflow.Id] = change.Workflow;
            });
        }
        foreach (var j in change.Jobs ?? [])
        {
            var previous = _jobs.GetValueOrDefault(j.Id)?.Definition.Group;
            ApplyJob(j);
            if (previous != null && previous != j.Definition.Group) InvalidateOverview(previous, j.Definition.Group);
            Changes.Publish((batch, access) =>
            {
                // 迁组改变历史可见性，旧范围中的数据不能继续保留或发送。
                if (previous != null && access.Contains(previous) != access.Contains(j.Definition.Group))
                    batch.Reset = true;
                else if (access.Contains(j.Definition.Group)) batch.Jobs[j.Id] = j;
            });
        }
        foreach (var t in change.Triggers ?? [])
        {
            ApplyTrigger(t);
            Changes.Publish((batch, access) =>
            {
                if (access.Contains(_jobs[t.JobId].Definition.Group)) batch.Triggers[t.Id] = t;
            });
        }
        foreach (var e in change.Executions ?? [])
        {
            // 已结束记录的复核只修改备注，不可重复计入成功率。
            ExecutionStatus? before = e.Version == 1 ? null : _active.GetValueOrDefault(e.Id)?.Status ?? e.Status;
            ApplyExecution(e);
            PublishOverview(e, before);
            LogTransition(e, before);
            Changes.Publish((batch, access) =>
            {
                if (!access.Contains(e.Snapshot.Group) || !access.Contains(_jobs[e.JobId].Definition.Group)) return;
                var first = batch.Executions.TryGetValue(e.Id, out var prior) ? prior.Before : before;
                batch.Executions[e.Id] = new(e, first);
            });
            if (e.Version == 1) SchedulerTelemetry.Fired.Add(1, new KeyValuePair<string, object?>("status", e.Status.ToString()));
        }
        if (change.Entries is { Count: > 0 } entries)
        {
            Changes.Publish((batch, access) =>
            {
                if (!access.Global) return;
                foreach (var entry in entries)
                    if (access.Allows("audit") || entry.Action is "告警" or "告警确认") batch.Entries.Add(entry);
            });
        }
    }
}
