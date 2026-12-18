namespace JobOrbit;

/// <summary>系统配置的安全投影，供全局管理员和审计员读取或接收推送。</summary>
public sealed record RuntimeSettings(long Version, RuntimeLimits Effective, RuntimeLimits Defaults,
    bool Overridden, int MaxWorkers, int CommandCapacity, int ReservedWorkers, bool CanPersist)
{
    public required RuntimePolicy Policy { get; init; }
    public required RuntimePolicy PolicyDefaults { get; init; }
    public required IReadOnlyList<SettingsRevision> Revisions { get; init; }
    public bool InMemory { get; init; }
}

/// <summary>旧版客户端只发送 Limits，不能因此丢弃其他管理员已配置的策略。</summary>
public sealed record SettingsCommand(long Version, RuntimeLimits? Limits = null, bool Reset = false)
{
    public RuntimePolicy? Policy { get; init; }
}

/// <summary>运维抽屉只接收原有只读阈值，避免分组账号通过增量推送读到配置历史和操作人。</summary>
internal sealed record OperationsPolicy(long SettingsVersion, int PauseAfterFailures, bool NotificationsEnabled,
    int AlertAfterFailures, int AlertCooldownMinutes, int SlowExecutionSeconds, int AlertQueueThreshold, int AlertDelaySeconds);

/// <summary>调度单写者校验并提交完整的运行配置。应用前先持久化，保证失败时继续使用原配置。</summary>
public sealed partial class SchedulerEngine
{
    private readonly RuntimeLimits _defaults;
    private volatile RuntimeLimits _limits;
    private readonly RuntimePolicy _policyDefaults;
    private RuntimePolicy _policy;
    private int ReservedWorkers => _options.WorkerGroups.Values.Sum(x => x.ReservedWorkers);

    /// <summary>从启动选项提取运行策略，告警服务与调度循环共享同一组默认规则。</summary>
    /// <param name="options">宿主已绑定的调度选项。</param>
    /// <returns>可安全交给控制台的策略快照。</returns>
    internal static RuntimePolicy HostPolicy(SchedulerOptions options) => new()
    {
        DispatchEnabled = options.DispatchEnabled,
        ManualRunsEnabled = options.ManualRunsEnabled,
        PriorityEnabled = options.PriorityEnabled,
        NotificationsEnabled = options.NotificationsEnabled,
        ConcurrencyLimit = options.MaxWorkers,
        ExecutionLogCapacity = options.ExecutionLogCapacity,
        CommandBatchSize = options.CommandBatchSize,
        DueBatchSize = options.DueBatchSize,
        AlertAfterFailures = options.AlertAfterFailures,
        AlertCooldownMinutes = options.AlertCooldownMinutes,
        SlowExecutionSeconds = options.SlowExecutionSeconds,
        AlertQueueThreshold = options.AlertQueueThreshold,
        AlertDelaySeconds = options.AlertDelaySeconds
    };

    private RuntimeSettings SettingsView() => new(_console.SettingsVersion, _limits, _defaults,
        _console.Limits != null || _console.Policy != null, _options.MaxWorkers, _options.CommandCapacity,
        ReservedWorkers, _store is IConsoleStore)
    {
        Policy = _policy,
        PolicyDefaults = _policyDefaults,
        InMemory = _store is MemorySchedulerStore,
        Revisions = _console.Revisions.Select(r => r.Policy.ExecutionLogCapacity.HasValue ? r :
            r with { Policy = r.Policy with { ExecutionLogCapacity = _policyDefaults.ExecutionLogCapacity } }).ToArray()
    };

    private static void CheckSettings(bool write)
    {
        if (SchedulerAccess.Current is { } a && (!a.Global || !a.Allows("admin") && (write || !a.Allows("audit"))))
            throw new SchedulerAccessDeniedException();
    }

    // 存储恢复与在线保存共用边界。非法设置不能进入持久化事务。
    private void ValidateSettings(RuntimeLimits limits, RuntimePolicy policy)
    {
        if (policy.ExecutionLogCapacity is < 1 or > 5000)
            throw new SchedulerValidationException("实时执行日志保留条数应为 1 至 5000。");
        if (_options.ReservedPending > 0 && limits.PendingLimit <= _options.ReservedPending)
            throw new SchedulerValidationException("队列上限必须大于关键分组的预留名额。");
        if (limits.PendingLimit < 0 || limits.PauseAfterFailures < 0 ||
            limits.DispatchesPerSecond is < 0 or > 100000 || limits.DrainTimeoutSeconds is < 0 or > 3600)
            throw new SchedulerValidationException("队列和失败次数不能为负数，每秒派发上限为 100000，停机宽限期最多 3600 秒。");
        if (policy.CommandBatchSize is < 1 or > 4096 || policy.DueBatchSize is < 1 or > 4096)
            throw new SchedulerValidationException("每轮处理数量应为 1 至 4096。");
        if (policy.ConcurrencyLimit is < 1 or > 1024 || policy.AlertAfterFailures < 1 ||
            policy.AlertCooldownMinutes is < 0 or > 43200 || policy.SlowExecutionSeconds < 0 ||
            policy.AlertQueueThreshold < 0 || policy.AlertDelaySeconds < 0)
            throw new SchedulerValidationException("请检查并发上限和告警阈值，连续失败次数至少为 1，冷却时间最多 43200 分钟。");
    }

    private void ApplyLimits()
    {
        var next = _console.Limits ?? _defaults;
        var policy = _console.Policy ?? _policyDefaults;
        ValidateSettings(next, policy);
        // 切换宿主时硬件容量可能不同。必须给无预留的分组留下至少一个共享槽位。
        var capacity = policy.ExecutionLogCapacity ?? _options.ExecutionLogCapacity;
        _policy = policy with
        {
            ConcurrencyLimit = Math.Clamp(policy.ConcurrencyLimit, ReservedWorkers + 1, _options.MaxWorkers),
            ExecutionLogCapacity = capacity
        };
        // 先提交配置才能裁剪内存，存储失败时不能误删用户正在查看的记录。
        ResizeExecutionLog(capacity);
        _alerts.ApplyPolicy(_policy);
        if (next.PauseAfterFailures == 0 || _limits.PauseAfterFailures == 0) _failureStreaks.Clear();
        if (next.DispatchesPerSecond == 0) _dispatchTimes.Clear();
        _limits = next;
    }

    /// <summary>读取无凭据的生效配置和启动默认值。</summary>
    /// <param name="ct">取消令牌。</param><returns>当前版本、配置和近期版本记录。</returns>
    public Task<RuntimeSettings> SettingsAsync(CancellationToken ct = default) =>
        SendAsync<RuntimeSettings>(s =>
        {
            CheckSettings(false);
            return ValueTask.FromResult(s.SettingsView());
        }, ct);

    /// <summary>为运维摘要提供运行值，避免从启动配置读取已经过期的阈值。</summary>
    /// <param name="ct">取消等待令牌。</param><returns>同一时刻的暂停规则和告警参数，不包含操作人及历史。</returns>
    internal Task<(OperationsPolicy Alerts, RetentionPolicy? Maintenance)> OperationsPolicyAsync(CancellationToken ct) =>
        SendAsync<(OperationsPolicy, RetentionPolicy?)>(s => ValueTask.FromResult((s.OperationsView(), s._console.Maintenance ?? (s._options.AutomaticTiering ? s._maintenanceDefaults : null))), ct);

    // 初次加载和后续推送共享同一组安全字段，避免把管理员专属配置混入运维摘要。
    private OperationsPolicy OperationsView() => new(_console.SettingsVersion, _limits.PauseAfterFailures,
        _policy.NotificationsEnabled, _policy.AlertAfterFailures, _policy.AlertCooldownMinutes,
        _policy.SlowExecutionSeconds, _policy.AlertQueueThreshold, _policy.AlertDelaySeconds);

    /// <summary>变更配置或恢复宿主默认值。降低上限只影响新派发，不取消已运行的任务。</summary>
    /// <param name="command">编辑开始时的版本、限制和策略，或明确的恢复指令。</param>
    /// <param name="ct">取消等待令牌。</param><returns>提交后的有效配置和最近十次变更。</returns>
    public Task<RuntimeSettings> ChangeSettingsAsync(SettingsCommand command, CancellationToken ct = default) =>
        SendAsync<RuntimeSettings>(async s =>
        {
            CheckSettings(true);
            if (s._store is not IConsoleStore) throw new SchedulerValidationException("当前存储不支持持久化管理配置。");
            if (command.Version != s._console.SettingsVersion) throw new SchedulerValidationException("配置已更新，请刷新后重试。");
            if (command.Reset != (command.Limits == null) || command.Reset && command.Policy != null)
                throw new SchedulerValidationException("请选择保存完整配置或恢复宿主默认值。");

            var limits = command.Limits ?? s._defaults;
            var policy = command.Reset ? s._policyDefaults : command.Policy ?? s._policy;
            if (!policy.ExecutionLogCapacity.HasValue) policy = policy with { ExecutionLogCapacity = s._policy.ExecutionLogCapacity };
            s.ValidateSettings(limits, policy);
            if (policy.ConcurrencyLimit <= s.ReservedWorkers || policy.ConcurrencyLimit > s._options.MaxWorkers)
                throw new SchedulerValidationException($"并发上限应为 {s.ReservedWorkers + 1} 至 {s._options.MaxWorkers}，需保留共享槽位。");

            var revision = new SettingsRevision(command.Version + 1, s.Now, SchedulerAccess.Current?.Actor ?? "system",
                command.Reset, limits, policy);
            // 只保留十次完整快照，限制控制台文档和增量消息的大小。恢复默认值后不再固定启动参数。
            var revisions = s._console.Revisions.Insert(0, revision);
            var state = s._console with
            {
                SettingsVersion = revision.Version,
                Limits = command.Limits,
                Policy = command.Reset ? null : command.Policy == null ? s._console.Policy : policy,
                Revisions = revisions.Count > 10 ? revisions.RemoveAt(10) : revisions
            };
            await s.CommitAsync(new StoreChange { Console = state });
            return s.SettingsView();
        }, ct);
}
