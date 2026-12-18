namespace JobOrbit;

/// <summary>由调度器的单写者受理一次性延迟执行，复用执行存储、时间堆与普通派发队列。</summary>
public sealed partial class SchedulerEngine
{
    /// <inheritdoc cref="IScheduler.TriggerAfterAsync"/>
    public Task<Guid> TriggerAfterAsync(Guid jobId, TimeSpan delay, Guid? requestId = null,
        string? payloadJson = null, CancellationToken ct = default) => SendAsync<Guid>(s =>
        s.AcceptReservationAsync(RequireTemplate(s.GetJob(jobId)), delay, null, requestId, payloadJson, automatic: false, create: false), ct);

    /// <summary>管理面板直接预约一笔 HTTP 请求，沿用手动执行开关及幂等规则。</summary>
    /// <param name="delay">从服务端受理起算的整秒延迟。</param><param name="payloadJson">本次请求的 HTTP 配置。</param>
    /// <param name="requestId">客户端提交标识，网络重试时保持不变。</param><param name="name">列表中显示的预约名称。</param>
    /// <param name="ct">取消等待令牌。</param><returns>预约对应的执行标识。</returns>
    public Task<Guid> TriggerHttpAfterAsync(TimeSpan delay, string payloadJson, Guid requestId,
        string? name = null, CancellationToken ct = default) => SendAsync<Guid>(s =>
        s.ReserveHttpAsync(delay, null, payloadJson, requestId, name, automatic: false), ct);

    // 首笔请求和无参数的共享定义同事务落库。请求内容只进入加密执行快照，避免任务、版本和规则随预约数量增长。
    private ValueTask<Guid> ReserveHttpAsync(TimeSpan? delay, DateTimeOffset? dueAt, string? json, Guid? requestId,
        string? name, bool automatic, BusinessReference? business = null)
    {
        const string key = "joborbit.http.delayed";
        if (SchedulerAccess.Current is { } caller && (!caller.Global || !caller.Allows("execute")))
            throw new SchedulerAccessDeniedException();
        if (_httpPayload == null) throw new SchedulerValidationException("宿主未启用内置 HTTP 处理器。");
        if (string.IsNullOrWhiteSpace(json)) throw new SchedulerValidationException("请填写本次 HTTP 请求。");
        name = name?.Trim();
        if (name?.Length > 80 || name?.Any(char.IsControl) == true)
            throw new SchedulerValidationException("预约名称最多 80 个字符，不能包含控制字符。");
        var create = !_jobKeys.TryGetValue(key, out var id);
        JobRecord job;
        if (create)
        {
            // 独立回调可能包含非幂等 POST。默认只尝试一次，仍受宿主工作线程和分组并发上限约束。
            var definition = new JobDefinition(key, "http", "HTTP 延迟请求",
                Concurrency: ConcurrencyPolicy.AllowConcurrent, Retry: new(MaxAttempts: 1));
            var now = Now;
            job = new(Guid.NewGuid(), 1, definition, JobStatus.Active, now, now) { HttpReservationsOnly = true };
        }
        else
        {
            job = GetJob(id);
            if (!job.HttpReservationsOnly)
                throw new SchedulerValidationException("任务标识 joborbit.http.delayed 已被其他任务使用，无法创建 HTTP 预约。");
        }
        return AcceptReservationAsync(job, delay, dueAt, requestId, json, automatic, create, name, business);
    }

    /// <inheritdoc cref="IScheduler.ScheduleAfterAsync{TJob}"/>
    public Task<Guid> ScheduleAfterAsync<TJob>(TimeSpan delay, object? payload = null, Guid? requestId = null,
        string? jobKey = null, CancellationToken ct = default) where TJob : class, IScheduledJob
        => ReserveAsync<TJob>(delay, null, payload, requestId, jobKey, ct);

    /// <inheritdoc cref="IScheduler.ScheduleAtAsync{TJob}"/>
    public Task<Guid> ScheduleAtAsync<TJob>(DateTimeOffset dueAt, object? payload = null, Guid? requestId = null,
        string? jobKey = null, CancellationToken ct = default) where TJob : class, IScheduledJob
        => ReserveAsync<TJob>(null, dueAt.ToUniversalTime(), payload, requestId, jobKey, ct);

    // 一种业务共用一个任务定义，不为每张订单创建任务、触发器或驻留线程。
    private Task<Guid> ReserveAsync<TJob>(TimeSpan? delay, DateTimeOffset? dueAt, object? payload,
        Guid? requestId, string? jobKey, CancellationToken ct, BusinessReference? business = null) where TJob : class, IScheduledJob
    {
        var json = SerializePayload(payload);
        return SendAsync<Guid>(s =>
        {
            var handler = s._registry.HandlerKey(typeof(TJob));
            if (typeof(TJob) == typeof(HttpJob) && jobKey == null)
                return s.ReserveHttpAsync(delay, dueAt, json, requestId, null, automatic: true, business);
            var key = jobKey ?? handler;
            var create = !s._jobKeys.TryGetValue(key, out var id);
            if (SchedulerAccess.Current is { } access && (!access.Allows("execute") || create && !access.Allows("edit")))
                throw new SchedulerAccessDeniedException();
            JobRecord job;
            if (create)
            {
                // 业务数据不能写入共用定义。首次创建与接收首笔预约同事务，失败不留空任务。
                var definition = new JobDefinition(key, handler, Concurrency: ConcurrencyPolicy.AllowConcurrent);
                CheckGroup(definition.Group);
                s.ValidateJob(definition);
                var now = s.Now;
                job = new(Guid.NewGuid(), 1, definition, JobStatus.Active, now, now);
            }
            else
            {
                job = RequireTemplate(s.GetJob(id));
                if (job.Definition.HandlerKey != handler)
                    throw new SchedulerValidationException("该任务标识已绑定其他处理器，请指定不同的 jobKey。");
            }
            return s.AcceptReservationAsync(job, delay, dueAt, requestId, json, automatic: true, create, business: business);
        }, ct);
    }

    // 管理端手动执行和业务预约独立去重。支付、过期等业务命令不能因管理员关闭手动执行而丢失。
    private async ValueTask<Guid> AcceptReservationAsync(JobRecord job, TimeSpan? delay, DateTimeOffset? dueAt,
        Guid? requestId, string? payloadJson, bool automatic, bool create, string? name = null, BusinessReference? business = null)
    {
        int? seconds = delay is { } interval ? TriggerDefinition.WholeSeconds(interval) : null;
        if (dueAt is { Year: < 2000 or > 9980 }) throw new SchedulerValidationException("预约时间须在 2000 至 9980 年之间。");
        if (requestId == Guid.Empty) throw new SchedulerValidationException("需要有效请求标识。");
        var source = automatic ? "scheduled" : "manual";
        var key = $"{source}:{job.Id:N}:{(requestId ?? Guid.NewGuid()):N}";
        if (!create && requestId.HasValue && await ResolveAsync(key) is { } existing)
        {
            if (business != null && await _store.FindExecutionAsync(existing, _stop) is { } prior &&
                CheckExecution(prior)!.Business != business)
                throw new SchedulerValidationException("该请求标识已绑定其他业务记录。");
            return existing;
        }
        if (!automatic && !_policy.ManualRunsEnabled) throw new SchedulerValidationException("管理员已关闭手动执行。");
        if (job.Status != JobStatus.Active) throw new SchedulerValidationException("该任务未启用。");
        // 业务方必须知道预约未被接受，才能重投。不能将容量不足时的跳过记录当作成功预约返回。
        if (AdmissionIssue(job, reservation: true) is { } issue &&
            (automatic || job.HttpReservationsOnly || !_limits.SkipOnOverflow || issue != "queue_full"))
            throw Refused(issue);
        var snapshot = payloadJson == null ? job : job with
        {
            Definition = job.Definition with
            {
                PayloadJson = payloadJson,
                Name = string.IsNullOrEmpty(name) ? job.Definition.Name : name,
                Retry = job.HttpReservationsOnly ? HttpJobOptions.ReservationPolicy(payloadJson) : job.Definition.Retry
            }
        };
        ValidateJob(snapshot.Definition);
        var now = Now;
        if (DateTimeOffset.MaxValue - now < delay) throw new SchedulerValidationException("计划执行时间超出范围。");
        // 绝对时间已过时仍保留原截止时刻，下一轮调度立即处理，便于识别延迟送达。
        var row = NewExecution(snapshot, null, key, dueAt ?? now + delay!.Value);
        var delayed = row with
        {
            Business = business, DelaySeconds = seconds, CreatedAtUtc = now, EnqueuedAtUtc = null,
            Status = row.IsTerminal ? row.Status : ExecutionStatus.Delayed
        };
        await CommitAsync(new(Jobs: create ? [job] : null, Executions: [delayed]));
        return delayed.Id;
    }

    // 到期才检查并发与任务状态。直接推进原实例的版本，崩溃恢复时不会再生成第二条执行。
    private async Task ActivateDelayedAsync(ExecutionRecord row)
    {
        var job = _jobs[row.JobId];
        var reason = job.Status switch
        {
            JobStatus.Deleted => "延迟执行到期时任务已删除",
            JobStatus.Paused => "延迟执行到期时任务已暂停",
            _ when SkipBusy(job) => "延迟执行到期时任务已有未完成的执行",
            _ => null
        };
        if (reason != null)
        {
            await CommitAsync(new(Executions: [row with
            {
                Version = row.Version + 1, Status = ExecutionStatus.Skipped, CompletedAtUtc = Now, Error = reason
            }]));
            return;
        }
        await CommitAsync(new(Executions: [row with
        {
            Version = row.Version + 1, Status = ExecutionStatus.Pending, EnqueuedAtUtc = Now
        }]));
        await RequestReplacementAsync(job.Id);
    }
}
