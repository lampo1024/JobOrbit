namespace EventScheduler;

/// <summary>系统配置页的安全投影。仅展示容量、运行限制和宿主默认值。</summary>
public sealed record RuntimeSettings(long Version, RuntimeLimits Effective, RuntimeLimits Defaults,
    bool Overridden, int MaxWorkers, int CommandCapacity, int ReservedWorkers, bool CanPersist);

/// <summary>变更需携带编辑时的版本。恢复默认值使用显式标记，防止漏传配置意外重置。</summary>
public sealed record SettingsCommand(long Version, RuntimeLimits? Limits = null, bool Reset = false);

/// <summary>单写者负责校验和持久化热配置。工作线程及停机路径读取同一份不可变快照。</summary>
public sealed partial class SchedulerEngine
{
    private readonly RuntimeLimits _defaults;
    private volatile RuntimeLimits _limits;

    // 额外分配的 Worker、邮箱容量及外部凭据均由宿主维护，不允许以任意配置路径写入。
    private RuntimeSettings SettingsView() => new(_console.SettingsVersion, _limits, _defaults,
        _console.Limits != null, _options.MaxWorkers, _options.CommandCapacity,
        _options.WorkerGroups.Values.Sum(x => x.ReservedWorkers), _store is IConsoleStore);

    private static void CheckSettings(bool write)
    {
        if (SchedulerAccess.Current is { } a && (!a.Global || !a.Allows("admin") && (write || !a.Allows("audit"))))
            throw new SchedulerAccessDeniedException();
    }

    private void ApplyLimits()
    {
        var next = _console.Limits ?? _defaults;
        if (next.PendingLimit < 0 || next.PauseAfterFailures < 0 || next.DispatchesPerSecond is < 0 or > 100000 ||
            next.DrainTimeoutSeconds is < 0 or > 3600) throw new InvalidOperationException("存储中的调度限制无效。");
        // 停用或重新启用连续失败阈值时，旧计数不属于本次观察区间。
        if (next.PauseAfterFailures == 0 || _limits.PauseAfterFailures == 0) _failureStreaks.Clear();
        if (next.DispatchesPerSecond == 0) _dispatchTimes.Clear();
        _limits = next;
    }

    /// <summary>读取无凭据的生效配置和启动默认值。</summary>
    /// <param name="ct">取消令牌。</param><returns>当前配置的版本和可热更新值。</returns>
    public Task<RuntimeSettings> SettingsAsync(CancellationToken ct = default) =>
        SendAsync<RuntimeSettings>(s =>
        {
            CheckSettings(false);
            return ValueTask.FromResult(s.SettingsView());
        }, ct);

    /// <summary>先持久化后切换，降低队列上限只影响新受理的执行，不取消原有执行。</summary>
    /// <param name="command">表单版本及待覆盖的限制，或恢复默认标识。</param><param name="ct">取消等待令牌。</param>
    /// <returns>保存后的生效配置。</returns>
    public Task<RuntimeSettings> ChangeSettingsAsync(SettingsCommand command, CancellationToken ct = default) =>
        SendAsync<RuntimeSettings>(async s =>
        {
            CheckSettings(true);
            if (s._store is not IConsoleStore) throw new SchedulerValidationException("当前存储不支持持久化管理配置。");
            if (command.Version != s._console.SettingsVersion) throw new SchedulerValidationException("配置已更新，请刷新后重试。");
            if (command.Reset != (command.Limits == null)) throw new SchedulerValidationException("请选择保存完整配置或恢复宿主默认值。");
            if (command.Limits is { } limits && (limits.PendingLimit < 0 || limits.PauseAfterFailures < 0 ||
                limits.DispatchesPerSecond is < 0 or > 100000 || limits.DrainTimeoutSeconds is < 0 or > 3600))
                throw new SchedulerValidationException("队列和失败次数不能为负数，每秒派发上限为 100000，停机宽限期最多 3600 秒。");
            var state = s._console with { SettingsVersion = command.Version + 1, Limits = command.Limits };
            await s.CommitAsync(new StoreChange { Console = state });
            return s.SettingsView();
        }, ct);
}
