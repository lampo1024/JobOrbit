namespace JobOrbit;

public sealed partial class SchedulerEngine
{
    // 每个未结束实例占一个名额，运行时保留重试名额，避免重试重新入队撑破上限。
    private bool IsFull(JobRecord job, int reserved = 0) => AdmissionIssue(job, reserved) != null;
    private readonly Dictionary<Guid, int> _failureStreaks = new();

    private ExecutionRecord NewExecution(JobRecord job, Guid? triggerId, string key, DateTimeOffset at,
        bool skip = false, string? reason = null, int reserved = 0)
    {
        // 时间与依赖事件必须推进游标，容量不足时记录跳过原因，避免在主循环空转。
        if (!skip && AdmissionIssue(job, reserved) is { } problem)
        {
            CountRejection(problem);
            skip = true;
            reason = "队列容量不足，已跳过";
        }
        var id = Guid.NewGuid();
        var snapshot = _httpPayload?.Protect(id, job.Definition) ?? job.Definition;
        var created = Now;
        return new(id, job.Id, triggerId, 1, key, snapshot, at, created,
            skip ? ExecutionStatus.Skipped : ExecutionStatus.Pending,
            CompletedAtUtc: skip ? created : null, Error: reason, Attempts: [])
            { EnqueuedAtUtc = skip ? null : created, AttemptDueAtUtc = at };
    }

    private bool SkipBusy(JobRecord job, int accepted = 0) => job.Definition.Concurrency == ConcurrencyPolicy.SkipIfRunning
        && (_activeByJob.GetValueOrDefault(job.Id) + accepted > 0);

    private bool CanFire(TriggerRecord t, DateTimeOffset at) =>
        (t.Definition.MaxFires == 0 || t.Fired < t.Definition.MaxFires) && TriggerCalculator.Allowed(t.Definition, at);

    private static TriggerRecord CountFire(TriggerRecord t, int count) =>
        t.Definition.MaxFires == 0 ? t : t with { Fired = t.Fired + count, Version = t.Version + 1 };

    private async Task FireAsync(TriggerRecord t)
    {
        var now = Now;
        var first = t.NextAtUtc!.Value;
        var job = _jobs[t.JobId];
        if (now >= t.Definition.EndAtUtc)
        {
            await CommitAsync(new(Triggers: [t with { NextAtUtc = null, Version = t.Version + 1 }]));
            return;
        }
        var missed = now - first > _options.MisfireThreshold;
        var policy = missed ? t.Definition.Misfire : MisfirePolicy.FireAll;
        var occurrences = new List<DateTimeOffset> { first };
        DateTimeOffset? next;
        if (policy == MisfirePolicy.FireLatest) occurrences[0] = _calculator.Latest(t, first, now);
        if (policy == MisfirePolicy.FireLimited && t.Definition.Kind != TriggerKind.FixedDelay)
        {
            while (occurrences.Count < t.Definition.CatchUpLimit &&
                _calculator.Next(t, occurrences[^1]) is { } candidate && candidate <= now)
                occurrences.Add(candidate);
        }
        if (t.Definition.Kind == TriggerKind.FixedDelay) next = null;
        else if (policy == MisfirePolicy.FireAll) next = _calculator.Next(t, first);
        else next = _calculator.Next(t, _calculator.Latest(t, first, now));

        var executions = new List<ExecutionRecord>();
        int accepted = 0;
        var capacity = t.Definition.MaxFires == 0 ? int.MaxValue : t.Definition.MaxFires - t.Fired;
        foreach (var at in occurrences)
        {
            if (accepted >= capacity) break;
            if (KeyLimitHit(executions.Count))
            {
                // 下一轮保留首个未消费的计划点，预算释放后再按错过策略继续。
                next = at;
                break;
            }
            var skip = policy == MisfirePolicy.Skip || SkipBusy(job, accepted);
            var e = NewExecution(job, t.Id, $"time:{t.Id:N}:{t.Generation}:{at.UtcTicks}", at, skip,
                policy == MisfirePolicy.Skip ? "Misfire skipped (one summary record)" : skip ? "Job already has unfinished execution" : null, accepted);
            executions.Add(e);
            if (!e.IsTerminal) accepted++;
        }
        Guid? waitingId = null;
        if (t.Definition.Kind == TriggerKind.FixedDelay)
        {
            var execution = executions[0];
            if (execution.IsTerminal) next = _calculator.Next(t, now);
            else waitingId = execution.Id;
        }
        if (accepted >= capacity) next = null;
        var updated = t with
        {
            Version = t.Version + 1,
            Fired = t.Fired + accepted,
            NextAtUtc = next,
            WaitingExecutionId = waitingId,
            PreviousAtUtc = executions[^1].ScheduledAtUtc
        };
        // 单事务：唯一触发键、执行实例、下一次触发时间。崩溃时不会只推进时间而丢失本次执行。
        await CommitAsync(new(Triggers: [updated], Executions: executions));
        if (accepted > 0) await RequestReplacementAsync(job.Id);
    }

    private Task ActivateRetryAsync(ExecutionRecord e) => CommitAsync(new(Executions: [e with
    {
        // 仅重试闹钟到期后重新入队，计划时间仍取闹钟目标以便发现调度器唤醒延迟。
        Version = e.Version + 1, Status = ExecutionStatus.Pending, NextRetryAtUtc = null,
        AttemptDueAtUtc = e.NextRetryAtUtc, EnqueuedAtUtc = Now
    }]));

    private async Task<Guid> AcceptAsync(JobRecord job, Guid? triggerId, string fireKey, DateTimeOffset at)
    {
        // 手动/事件重投以调用方提供的 ID 去重；时间触发由版本 + 唯一 FireKey 保证。
        if (await ResolveAsync(fireKey) is { } existing) return existing;
        if (AdmissionIssue(job) is { } issue && (issue == "memory_keys" || !_limits.SkipOnOverflow && triggerId == null))
            throw Refused(issue);
        var skip = SkipBusy(job);
        var execution = NewExecution(job, triggerId, fireKey, at, skip, skip ? "Job already has unfinished execution" : null);
        var origin = triggerId is { } tid ? _triggers[tid] : null;
        await CommitAsync(new(Triggers: !execution.IsTerminal && origin?.Definition.MaxFires > 0 ? [CountFire(origin, 1)] : null, Executions: [execution]));
        if (!execution.IsTerminal) await RequestReplacementAsync(job.Id);
        return execution.Id;
    }

    private async Task RequestReplacementAsync(Guid jobId)
    {
        if (_jobs[jobId].Definition.Concurrency != ConcurrencyPolicy.ReplaceRunning) return;
        // 只取消正在运行的旧实例。必须等待真实退出，不能提前释放并发槽。
        foreach (var e in _running.Keys.Select(id => _active.GetValueOrDefault(id)).OfType<ExecutionRecord>()
                     .Where(x => x.JobId == jobId && x.Status == ExecutionStatus.Running && !x.CancelRequested).ToArray())
            await CancelActiveAsync(e);
    }

    private async Task<ExecutionRecord> CancelActiveAsync(ExecutionRecord e)
    {
        if (e.IsTerminal || e.CancelRequested) return e;
        if (e.Status == ExecutionStatus.Running)
        {
            var updated = e with { Version = e.Version + 1, CancelRequested = true };
            await CommitAsync(new(Executions: [updated]));
            if (_running.TryGetValue(e.Id, out var slot)) RequestCancel(slot);
            return updated;
        }
        var terminal = e with
        {
            Version = e.Version + 1,
            Status = ExecutionStatus.Cancelled,
            CancelRequested = true,
            CompletedAtUtc = Now,
            NextRetryAtUtc = null,
            Error = "Cancelled before dispatch"
        };
        await FinishAsync(terminal, Now);
        return terminal;
    }

    private async Task FinishAsync(ExecutionRecord e, DateTimeOffset finishedAt)
    {
        TriggerRecord? next = null;
        // 更新/删除触发器后，旧执行不再有权推进新的 fixed-delay 规则。
        if (e.IsTerminal && e.TriggerId is { } tid && _triggers.TryGetValue(tid, out var t)
            && t.WaitingExecutionId == e.Id && t.Status != TriggerStatus.Deleted)
            next = t with
            {
                Version = t.Version + 1,
                WaitingExecutionId = null,
                NextAtUtc = _calculator.Next(t, finishedAt)
            };
        var executions = new List<ExecutionRecord> { e };
        var advanced = new List<TriggerRecord>();
        if (next != null) advanced.Add(next);
        var acceptedByJob = new Dictionary<Guid, int>();
        var acceptedDependencies = 0;
        // 成功依赖触发与父执行完成同事务提交，避免父成功后、子任务入队前宕机丢失。
        if (e.Status == ExecutionStatus.Succeeded)
        {
            foreach (var target in MatchingRules(TriggerKind.AfterSuccess, e.Snapshot.Key, finishedAt))
            {
                if (KeyLimitHit(executions.Count - 1))
                {
                    // 成功依赖与父执行同事务。不能为了记录跳过而突破预算，也不能重跑已完成的父任务。
                    CountRejection("memory_keys");
                    _alerts.Notify(_jobs[e.JobId], e.Id, "去重键预算已满，部分成功依赖未入队，请核对补跑", 1, Now);
                    break;
                }
                var job = _jobs[target.JobId];
                var skip = SkipBusy(job, acceptedByJob.GetValueOrDefault(job.Id));
                executions.Add(NewExecution(job, target.Id, $"dependency:{target.Id:N}:{e.Id:N}", finishedAt,
                    skip, skip ? "Job already has unfinished execution" : null, acceptedDependencies - 1));
                if (!executions[^1].IsTerminal && target.Definition.MaxFires > 0) advanced.Add(CountFire(target, 1));
                if (!executions[^1].IsTerminal)
                {
                    acceptedDependencies++;
                    ChangeCount(acceptedByJob, job.Id, 1);
                }
            }
        }
        JobRecord? pause = null;
        if (_limits.PauseAfterFailures > 0)
        {
            if (e.Status == ExecutionStatus.Succeeded) _failureStreaks.Remove(e.JobId);
            if (e.Status is ExecutionStatus.Failed or ExecutionStatus.DeadLetter)
            {
                var count = _failureStreaks[e.JobId] = _failureStreaks.GetValueOrDefault(e.JobId) + 1;
                var owner = _jobs[e.JobId];
                if (count >= _limits.PauseAfterFailures && owner.Status == JobStatus.Active)
                    pause = owner with
                    {
                        Status = JobStatus.Paused,
                        UpdatedAtUtc = Now,
                        Version = owner.Version + 1,
                        PauseReason = $"连续失败 {count} 次，已自动暂停"
                    };
            }
        }
        // 流程状态、前置执行终态与派生执行原子写入，避免多分支并发完成时重复推进。
        var flow = AdvanceWorkflow(e, executions);
        await CommitAsync(new(Jobs: pause is null ? null : [pause], Triggers: advanced.Count > 0 ? advanced : null,
            Executions: executions, Workflow: flow));
        if (pause != null) _alerts.Notify(pause, e.Id, pause.PauseReason!, _failureStreaks[e.JobId], Now);
        foreach (var jobId in acceptedByJob.Keys) await RequestReplacementAsync(jobId);
    }

    private async Task RecoverRunningAsync(ExecutionRecord e)
    {
        var now = Now;
        var result = e with
        {
            Version = e.Version + 1,
            Status = ExecutionStatus.RetryWaiting,
            StartedAtUtc = null,
            NextRetryAtUtc = now,
            Error = "Previous process interrupted",
            Attempts = e.Attempts.Add(new(e.Attempt, e.StartedAtUtc ?? e.CreatedAtUtc, now,
                AttemptOutcome.Interrupted, "Previous process interrupted")
                { EnqueuedAtUtc = e.EnqueuedAtUtc, PlannedAtUtc = e.AttemptDueAtUtc })
        };
        if (e.CancelRequested)
            result = result with { Status = ExecutionStatus.Cancelled, CompletedAtUtc = now, NextRetryAtUtc = null };
        else if (e.Attempt >= EffectiveRetry(e).MaxAttempts)
            result = result with { Status = ExecutionStatus.DeadLetter, CompletedAtUtc = now, NextRetryAtUtc = null };
        await FinishAsync(result, now);
    }

    private static RetryPolicy EffectiveRetry(ExecutionRecord e) => e.Snapshot.Retry ?? new RetryPolicy();
}
