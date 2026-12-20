namespace JobOrbit;

public sealed partial class SchedulerEngine
{
    private JobRecord GetJob(Guid id)
    {
        if (!_jobs.TryGetValue(id, out var j)) throw new SchedulerValidationException("Job not found.");
        CheckGroup(j.Definition.Group);
        return j;
    }
    private TriggerRecord GetTrigger(Guid id) => _triggers.TryGetValue(id, out var t) ? t : throw new SchedulerValidationException("Trigger not found.");
    private JobRecord ExistingJob(Guid id)
    {
        var j = GetJob(id);
        if (j.Status == JobStatus.Deleted) throw new SchedulerValidationException("Job deleted.");
        return j;
    }
    // 共享预约没有默认请求，普通任务操作不能让它在缺少输入时派发，也不能覆盖其他预约的配置。
    private static JobRecord RequireTemplate(JobRecord job) => job.HttpReservationsOnly
        ? throw new SchedulerValidationException("该任务仅用于独立 HTTP 预约，请在延迟计划中创建请求。")
        : job;
    private void ValidateJob(JobDefinition d)
    {
        if (d is null) throw new SchedulerValidationException("Job definition required.");
        TriggerCalculator.ValidateKey(d.Key, "JobKey");
        TriggerCalculator.ValidateKey(d.HandlerKey, "HandlerKey");
        if (!_registry.Contains(d.HandlerKey)) throw new SchedulerValidationException("处理器未注册。");
        if (d.Tags is null || d.Tags.Count > 20 || d.Tags.Any(tag => string.IsNullOrWhiteSpace(tag) ||
            tag.Length > 32 || tag != tag.Trim() || tag.IndexOfAny([',', '，']) >= 0 || tag.Any(char.IsControl)) ||
            d.Tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() != d.Tags.Count)
            throw new SchedulerValidationException("最多 20 个不同标签，每个 1 至 32 字，不能含逗号或首尾空格。");
        if (d.Owner is { } owner && (string.IsNullOrWhiteSpace(owner) || owner.Length > 100 ||
            owner != owner.Trim() || owner.Any(char.IsControl)))
            throw new SchedulerValidationException("负责人应为 1 至 100 字，不能含控制字符或首尾空格。");
        if (d.Priority is < 0 or > 10) throw new SchedulerValidationException("优先级应为 0 至 10。");
        if (d.Group is null || d.Group.Length > 100 || d.Name?.Length > 200 || !Enum.IsDefined(d.Concurrency)
            || d.MaxConcurrency is < 1 or > 1024 || d.TimeoutSeconds is < 1 or > 86400)
            throw new SchedulerValidationException("Invalid job options.");
        if (d.Alerts is { } rule && (rule.AfterFailures is < 1 or > 100000 || rule.NoSuccessMinutes is < 0 or > 525600 ||
            rule.DelaySeconds is < 0 or > 86400 || rule.QuietStart.HasValue != rule.QuietEnd.HasValue ||
            string.IsNullOrWhiteSpace(rule.TimeZoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(rule.TimeZoneId, out _) ||
            rule.Channel != null && !_options.Channels.Any(c => c.Name == rule.Channel && c.Enabled &&
                (c.JobKey == null || c.JobKey == d.Key) && (c.Owner == null || c.Owner == d.Owner))))
            throw new SchedulerValidationException("请核对通知渠道、静默时段、时区与告警阈值。");
        TriggerCalculator.ValidateJson(d.PayloadJson);
        _registry.ValidatePayload(d.HandlerKey, d.PayloadJson);
        var r = d.Retry ?? new RetryPolicy();
        if (r.MaxAttempts is < 1 or > 100 || r.InitialDelaySeconds is < 1 or > 86400 || r.MaxDelaySeconds < r.InitialDelaySeconds
            || r.MaxDelaySeconds > 86400 || !double.IsFinite(r.JitterRatio) || r.JitterRatio is < 0 or > 1)
            throw new SchedulerValidationException("Invalid retry options.");
    }
    private TriggerRecord NewTrigger(Guid jobId, string jobKey, TriggerDefinition d)
    {
        d = _calculator.Validate(d);
        ValidateDependency(jobKey, d, null);
        var t = new TriggerRecord(Guid.NewGuid(), jobId, 1, d, TriggerStatus.Active, null);
        return t with { NextAtUtc = _calculator.First(t, Now) };
    }

    private void ValidateDependency(string target, TriggerDefinition d, Guid? replacing)
    {
        if (d.Kind != TriggerKind.AfterSuccess) return;
        var source = d.EventKey!;
        // 分组管理员不能通过成功依赖观察无权查看的任务。
        if (SchedulerAccess.Current is { Global: false } && (!_jobKeys.TryGetValue(source, out var id) || !Visible(_jobs[id])))
            throw new SchedulerAccessDeniedException();
        AddDependencyEdge(DependencyGraph(replacing), source, target);
    }

    public Task<JobRecord> RegisterAsync(JobDefinition definition, TriggerDefinition? trigger = null, CancellationToken ct = default)
        => RegisterWithRulesAsync(definition, trigger, null, ct);

    /// <summary>一次提交新任务和首个规则，或复制现有规则。复制得到的规则默认暂停，避免重复触发。</summary>
    /// <param name="definition">新任务定义。</param><param name="trigger">可选的首个触发器。</param>
    /// <param name="copyFrom">可选的源任务，与首个触发器互斥。</param><param name="ct">取消等待令牌。</param>
    /// <returns>持久化后的新任务。</returns>
    public Task<JobRecord> RegisterWithRulesAsync(JobDefinition definition, TriggerDefinition? trigger, Guid? copyFrom, CancellationToken ct)
        => SendAsync<JobRecord>(s => s.CreateJobAsync(definition, trigger, copyFrom), ct);

    // 仅在调度线程内调用。程序化计划已检查过重复声明，创建时仍需走与管理界面相同的校验。
    private async ValueTask<JobRecord> CreateJobAsync(JobDefinition definition, TriggerDefinition? trigger, Guid? copyFrom)
    {
        ValidateJob(definition);
        CheckGroup(definition.Group);
        if (_jobKeys.ContainsKey(definition.Key)) throw new SchedulerValidationException("Job key already exists (including tombstones).");
        var now = Now;
        var j = new JobRecord(Guid.NewGuid(), 1, definition, JobStatus.Active, now, now);
        var rules = new List<TriggerRecord>();
        if (trigger is not null) rules.Add(NewTrigger(j.Id, definition.Key, trigger));
        if (copyFrom is { } source)
        {
            if (trigger is not null) throw new SchedulerValidationException("复制规则和新建触发器不能同时使用。");
            ExistingJob(source);
            foreach (var original in _triggers.Values.Where(t => t.JobId == source && t.Status != TriggerStatus.Deleted))
                rules.Add(NewTrigger(j.Id, definition.Key, original.Definition) with { Status = TriggerStatus.Paused });
        }
        await CommitAsync(new(Jobs: [j], Triggers: rules));
        return j;
    }

    public Task<JobRecord> UpdateJobAsync(Guid jobId, JobDefinition definition, CancellationToken ct = default)
        => UpdateJobCheckedAsync(jobId, definition, null, ct);

    /// <summary>单写者内核对任务版本和新分组，避免权限检查与写入之间的竞争。</summary>
    /// <param name="jobId">任务。</param><param name="definition">新配置。</param>
    /// <param name="expectedVersion">表单版本。</param><param name="ct">取消令牌。</param><returns>保存结果。</returns>
    public Task<JobRecord> UpdateJobCheckedAsync(Guid jobId, JobDefinition definition, long? expectedVersion, CancellationToken ct = default)
        => SendAsync<JobRecord>(s => s.SaveDefinitionAsync(jobId, definition, expectedVersion, null), ct);

    // 编辑和回滚在同一写入边界复查当前归属与目标分组，旧版本不能绕过新的宿主校验。
    private async ValueTask<JobRecord> SaveDefinitionAsync(Guid jobId, JobDefinition definition, long? expectedVersion, long? restoredFrom)
    {
        var job = RequireTemplate(ExistingJob(jobId));
        if (expectedVersion.HasValue && expectedVersion != job.Version)
            throw new SchedulerValidationException("任务已被其他人修改，请刷新后对比版本。");
        if (definition == null || job.Definition.Key != definition.Key) throw new SchedulerValidationException("Job key is immutable.");
        CheckGroup(definition.Group);
        ValidateJob(definition);
        job = job with { Version = job.Version + 1, Definition = definition, UpdatedAtUtc = Now };
        await CommitAsync(new(Jobs: [job]), restoredFrom);
        return job;
    }
    public Task<JobRecord> SetJobStatusAsync(Guid jobId, JobStatus status, CancellationToken ct = default)
        => SendAsync<JobRecord>(async s =>
        {
            var j = s.GetJob(jobId);
            if (j.HttpReservationsOnly)
            {
                if (SchedulerAccess.Current is { Global: false }) throw new SchedulerAccessDeniedException();
                if (status == JobStatus.Deleted) throw new SchedulerValidationException("共享 HTTP 预约任务只允许暂停或恢复。");
            }
            if (!Enum.IsDefined(status) || (j.Status == JobStatus.Deleted && status != JobStatus.Deleted))
                throw new SchedulerValidationException("Invalid job status transition.");
            if (j.Status == status) return j;
            j = j with { Version = j.Version + 1, Status = status, PauseReason = null, UpdatedAtUtc = s.Now };
            await s.CommitAsync(new(Jobs: [j]));
            return j;
        }, ct);
    public Task<TriggerRecord> AddTriggerAsync(Guid jobId, TriggerDefinition definition, CancellationToken ct = default)
        => SendAsync<TriggerRecord>(async s =>
        {
            var job = RequireTemplate(s.ExistingJob(jobId));
            var t = s.NewTrigger(jobId, job.Definition.Key, definition);
            await s.CommitAsync(new(Triggers: [t]));
            return t;
        }, ct);
    public Task<TriggerRecord> UpdateTriggerAsync(Guid triggerId, TriggerDefinition definition, CancellationToken ct = default)
        => UpdateTriggerCheckedAsync(triggerId, definition, null, ct);

    /// <summary>以规则代数校验编辑冲突，正常执行推进游标不产生误报。</summary>
    /// <param name="triggerId">规则。</param><param name="definition">新配置。</param>
    /// <param name="generation">表单中的规则代数。</param><param name="ct">取消令牌。</param><returns>保存结果。</returns>
    public Task<TriggerRecord> UpdateTriggerCheckedAsync(Guid triggerId, TriggerDefinition definition, long? generation, CancellationToken ct = default)
        => SendAsync<TriggerRecord>(async s =>
        {
            var t = s.GetTrigger(triggerId); s.ExistingJob(t.JobId);
            if (t.Status == TriggerStatus.Deleted) throw new SchedulerValidationException("Trigger deleted.");
            if (generation.HasValue && generation != t.Generation) throw new SchedulerValidationException("触发器已变更，请刷新。");
            // 规则变更使用新版本，重置等待中的 fixed-delay 关联。
            var normalized = s._calculator.Validate(definition);
            // 日历日期数组反序列化后引用不同，相同表单不能重置次数上限和已推进的游标。
            if (SameRule(normalized, t.Definition)) return t;
            s.ValidateDependency(s._jobs[t.JobId].Definition.Key, normalized, t.Id);
            t = t with { Version = t.Version + 1, Generation = t.Generation + 1, Fired = 0, Definition = normalized, WaitingExecutionId = null, PreviousAtUtc = null };
            t = t with { NextAtUtc = s._calculator.First(t, s.Now) };
            await s.CommitAsync(new(Triggers: [t]));
            return t;
        }, ct);
    public Task<TriggerRecord> SetTriggerStatusAsync(Guid triggerId, TriggerStatus status, CancellationToken ct = default)
        => SendAsync<TriggerRecord>(async s =>
        {
            var t = s.GetTrigger(triggerId); s.ExistingJob(t.JobId);
            if (!Enum.IsDefined(status) || (t.Status == TriggerStatus.Deleted && status != TriggerStatus.Deleted))
                throw new SchedulerValidationException("Invalid trigger status transition.");
            if (t.Status == status) return t;
            t = t with
            {
                Version = t.Version + 1,
                Status = status,
                ResumeAtUtc = null,
                NextAtUtc = status == TriggerStatus.Deleted ? null : t.NextAtUtc,
                WaitingExecutionId = status == TriggerStatus.Deleted ? null : t.WaitingExecutionId
            };
            await s.CommitAsync(new(Triggers: [t]));
            return t;
        }, ct);
    public Task<Guid> TriggerNowAsync(Guid jobId, Guid? requestId = null, CancellationToken ct = default)
        => SendAsync<Guid>(async s =>
        {
            var job = RequireTemplate(s.GetJob(jobId));
            var key = $"manual:{jobId:N}:{(requestId ?? Guid.NewGuid()):N}";
            if (requestId is not null && await s.ResolveAsync(key) is { } existing) return existing;
            if (!s._policy.ManualRunsEnabled) throw new SchedulerValidationException("管理员已关闭手动执行。");
            if (job.Status != JobStatus.Active) throw new SchedulerValidationException("Job is not active.");
            return await s.AcceptAsync(job, null, key, s.Now);
        }, ct);
    public Task<IReadOnlyList<Guid>> PublishEventAsync(string eventKey, Guid eventId, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<Guid>>(async s =>
        {
            TriggerCalculator.ValidateKey(eventKey, "EventKey");
            if (eventId == Guid.Empty) throw new SchedulerValidationException("Event ID cannot be empty.");
            var ids = new List<Guid>();
            foreach (var t in s.MatchingRules(TriggerKind.Event, eventKey, s.Now).ToArray())
                ids.Add(await s.AcceptAsync(s._jobs[t.JobId], t.Id, $"event:{t.Id:N}:{eventId:N}", s.Now));
            return ids;
        }, ct);
    public Task<ExecutionRecord> CancelExecutionAsync(Guid executionId, CancellationToken ct = default)
        => SendAsync<ExecutionRecord>(async s =>
        {
            if (s._active.TryGetValue(executionId, out var e)) { s.CheckExecution(e); return await s.CancelActiveAsync(await s.FullRecordAsync(e)); }
            return s.CheckExecution(await s._store.FindExecutionAsync(executionId, s._stop)) ?? throw new SchedulerValidationException("Execution not found.");
        }, ct);
    public Task<IReadOnlyList<JobRecord>> ListJobsAsync(CancellationToken ct = default)
        => SendAsync<IReadOnlyList<JobRecord>>(s => ValueTask.FromResult<IReadOnlyList<JobRecord>>(s._jobs.Values.Where(Visible).OrderBy(j => j.Definition.Key).ToArray()), ct);
    public Task<IReadOnlyList<TriggerRecord>> ListTriggersAsync(Guid jobId, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<TriggerRecord>>(s =>
        {
            s.GetJob(jobId);
            return ValueTask.FromResult<IReadOnlyList<TriggerRecord>>(s._triggersByJob.TryGetValue(jobId, out var ids) ? ids.Select(id => s._triggers[id]).ToArray() : []);
        }, ct);
    public Task<ExecutionRecord?> GetExecutionAsync(Guid executionId, CancellationToken ct = default)
        => SendAsync<ExecutionRecord?>(async s => s.CheckExecution(s._active.TryGetValue(executionId, out var e)
            ? (await s.FullRecordAsync(e)) with { LiveReport = s._running.GetValueOrDefault(executionId)?.Journal.Snapshot() }
            : await s._store.FindExecutionAsync(executionId, s._stop)), ct);
    public Task<IReadOnlyList<ExecutionRecord>> GetHistoryAsync(Guid? jobId = null, int limit = 100, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<ExecutionRecord>>(async s =>
        {
            if (SchedulerAccess.Current is { Global: false }) throw new SchedulerAccessDeniedException();
            if (limit is < 1 or > 1000) throw new SchedulerValidationException("Limit must be 1~1000.");
            return await s._store.HistoryAsync(jobId, limit, s._stop);
        }, ct);
    // 这些计数只在 Apply 阶段修改，存储恢复与正常提交共用入口。分组账号按任务及原始分组聚合，
    // 同一个任务积压数万笔订单时，读取快照不再复制、扫描全部订单。
    private int _jobCount, _triggerCount, _delayedCount, _retryCount;
    private readonly Dictionary<(Guid Job, string Group, ExecutionStatus Status), int> _scopeCounts = [];
    private System.Collections.Immutable.ImmutableDictionary<Guid, int> _delayedByJob =
        System.Collections.Immutable.ImmutableDictionary<Guid, int>.Empty;

    private void TrackActive(ExecutionRecord row, int delta)
    {
        var key = (row.JobId, row.Snapshot.Group, row.Status);
        var count = _scopeCounts.GetValueOrDefault(key) + delta;
        if (count == 0) _scopeCounts.Remove(key);
        else _scopeCounts[key] = count;
        TrackWorkerGroup(row, delta);
        if (row.Status == ExecutionStatus.RetryWaiting) _retryCount += delta;
        if (row.Status != ExecutionStatus.Delayed) return;
        _delayedCount += delta;
        if (CompactReservations) _coldCount += delta;
        var next = _delayedByJob.GetValueOrDefault(row.JobId) + delta;
        _delayedByJob = next == 0 ? _delayedByJob.Remove(row.JobId) : _delayedByJob.SetItem(row.JobId, next);
    }

    /// <summary>在调度线程一次读取运行槽及分组可见性，快照和实时通知复用同一份任务并发计数。</summary>
    /// <param name="ct">请求取消令牌。</param><returns>当前账号可见的运行状态与各任务的运行实例数。</returns>
    public Task<SchedulerSnapshot> GetSnapshotAsync(CancellationToken ct = default) =>
        SendAsync<SchedulerSnapshot>(s =>
        {
            var access = SchedulerAccess.Current;
            if (access is { Global: false })
            {
                // 任务迁组时还要核验已接受执行的快照分组，避免通过汇总推断其他分组的活动。
                var byJob = new Dictionary<Guid, int>();
                var delayed = new Dictionary<Guid, int>();
                int pending = 0, retries = 0;
                foreach (var (key, count) in s._scopeCounts)
                {
                    if (!Visible(s._jobs[key.Job]) || !access.Contains(key.Group)) continue;
                    switch (key.Status)
                    {
                        case ExecutionStatus.Pending: pending += count; break;
                        case ExecutionStatus.RetryWaiting: retries += count; break;
                        case ExecutionStatus.Running: ChangeCount(byJob, key.Job, count); break;
                        case ExecutionStatus.Delayed: ChangeCount(delayed, key.Job, count); break;
                    }
                }
                return ValueTask.FromResult(new SchedulerSnapshot(
                    s._jobs.Values.Count(j => Visible(j) && j.Status != JobStatus.Deleted),
                    s._triggers.Values.Count(t => Visible(s._jobs[t.JobId]) && t.Status != TriggerStatus.Deleted),
                    pending, byJob.Values.Sum(), retries,
                    0, null, s._policy.ConcurrencyLimit, s._limits.PendingLimit)
                {
                    Delayed = delayed.Values.Sum(), DelayedByJob = delayed,
                    DispatchEnabled = s._policy.DispatchEnabled,
                    ManualRunsEnabled = s._policy.ManualRunsEnabled,
                    RunningByJob = byJob
                });
            }
            return ValueTask.FromResult(s.GlobalSnapshot());
        }, ct);

    // 资源监控和普通管理快照在同一轮命令中取值，避免并发占用和分组计数来自不同批次。
    private SchedulerSnapshot GlobalSnapshot() => new(
        _jobCount, _triggerCount, _pendingNodes.Count, _running.Count,
        _retryCount, _heap.Count + _reservationTimers.Count,
        TryPeek(out _, out var at) ? at : null, _policy.ConcurrencyLimit, _limits.PendingLimit)
    {
        Delayed = _delayedCount, DelayedByJob = _delayedByJob,
        DispatchEnabled = _policy.DispatchEnabled,
        ManualRunsEnabled = _policy.ManualRunsEnabled,
        RunningByJob = new Dictionary<Guid, int>(_runningByJob)
    };
}
