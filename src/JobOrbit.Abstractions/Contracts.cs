namespace JobOrbit;

public interface IScheduledJob
{
    ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken);
}

/// <summary>有返回值的任务处理器。沿用 IScheduledJob 注册和中间件管道，自动把结果写入当次执行报告。</summary>
/// <typeparam name="TResult">文本或可序列化的业务返回类型，返回空值时不产生正文。</typeparam>
public interface IScheduledJob<TResult> : IScheduledJob
{
    /// <summary>执行业务逻辑。未返回结果的旧处理器可以继续使用 IScheduledJob。</summary>
    /// <param name="context">包含执行快照和进度日志的上下文。</param>
    /// <param name="cancellationToken">取消或超时令牌。</param><returns>需要保存到历史中的业务结果。</returns>
    ValueTask<TResult> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken);

    /// <summary>将类型化返回值写入现有工作线程持有的日志，避免破坏旧接口。</summary>
    /// <param name="context">当前尝试上下文。</param><param name="cancellationToken">执行取消令牌。</param>
    /// <returns>业务完成和结果记录的异步操作。</returns>
    async ValueTask IScheduledJob.ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        var result = await ExecuteWithResultAsync(context, cancellationToken);
        if (result is string text) context.Journal.SetResult(text);
        else if (result is not null) context.Journal.SetJsonResult(result);
    }
}

public delegate ValueTask JobExecutionDelegate(JobExecutionContext context, CancellationToken cancellationToken);

public interface IJobExecutionMiddleware
{
    ValueTask InvokeAsync(JobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken);
}

/// <summary>自定义时间规则必须纯函数、线程安全，且 Next 返回严格大于 after 的时间。</summary>
public interface ICustomTriggerRule
{
    string Key { get; }
    DateTimeOffset? Next(TriggerDefinition definition, DateTimeOffset afterUtc);
    DateTimeOffset? Latest(TriggerDefinition definition, DateTimeOffset firstDueUtc, DateTimeOffset nowUtc);
}

public interface IScheduler
{
    /// <summary>可靠发布业务参数。首次匹配后冻结目标，拥堵时只重投未受理的目标。</summary>
    /// <param name="eventKey">主题。</param><param name="eventId">全局唯一事件 ID。</param>
    /// <param name="payload">业务参数。</param><param name="ct">取消等待。</param><returns>逐目标回执。</returns>
    Task<EventDelivery> PublishReliableEventAsync(string eventKey, Guid eventId, object payload, CancellationToken ct = default)
        => throw new NotSupportedException("当前调度器不支持可靠事件。");

    /// <summary>根据稳定事件 ID 查询投递状态与执行 ID。</summary>
    /// <param name="eventId">原事件 ID。</param><param name="ct">取消等待。</param><returns>不存在时返回空。</returns>
    Task<EventDelivery?> GetEventDeliveryAsync(Guid eventId, CancellationToken ct = default)
        => throw new NotSupportedException("当前调度器不支持可靠事件。");

    /// <summary>用稳定业务引用和请求标识预约一次检查，适合事务发件箱重投。</summary>
    /// <typeparam name="TJob">已注册的业务处理器。</typeparam>
    /// <param name="business">可检索的非敏感标识。</param><param name="dueAt">业务原截止时间。</param>
    /// <param name="payload">业务输入。</param><param name="requestId">同一业务操作重投时保持不变。</param>
    /// <param name="jobKey">共享任务键。</param><param name="ct">取消等待令牌。</param>
    /// <returns>已受理的执行 ID。</returns>
    Task<Guid> ScheduleBusinessAsync<TJob>(BusinessReference business, DateTimeOffset dueAt, object? payload,
        Guid requestId, string? jobKey = null, CancellationToken ct = default) where TJob : class, IScheduledJob
        => throw new NotSupportedException("当前调度器不支持业务预约。");

    /// <summary>按预期版本原子改期或撤销，已进入派发阶段的预约拒绝变更。</summary>
    /// <param name="executionId">预约执行标识。</param><param name="command">幂等变更请求。</param>
    /// <param name="ct">取消等待。</param><returns>持久化的变更凭据。</returns>
    Task<ReservationReceipt> ChangeReservationAsync(Guid executionId, ReservationCommand command, CancellationToken ct = default)
        => throw new NotSupportedException("当前调度器不支持改期。");

    Task<JobRecord> RegisterAsync(JobDefinition definition, TriggerDefinition? trigger = null, CancellationToken ct = default);
    Task<JobRecord> UpdateJobAsync(Guid jobId, JobDefinition definition, CancellationToken ct = default);
    Task<JobRecord> SetJobStatusAsync(Guid jobId, JobStatus status, CancellationToken ct = default);
    Task<TriggerRecord> AddTriggerAsync(Guid jobId, TriggerDefinition definition, CancellationToken ct = default);
    Task<TriggerRecord> UpdateTriggerAsync(Guid triggerId, TriggerDefinition definition, CancellationToken ct = default);
    Task<TriggerRecord> SetTriggerStatusAsync(Guid triggerId, TriggerStatus status, CancellationToken ct = default);
    Task<Guid> TriggerNowAsync(Guid jobId, Guid? requestId = null, CancellationToken ct = default);
    /// <summary>按受理时的任务快照预约一次执行，返回后无需调用方保持连接。</summary>
    /// <param name="jobId">已启用任务的标识。</param>
    /// <param name="delay">从受理时刻起算的整数秒，最短 1 秒，最长 3650 天。</param>
    /// <param name="requestId">同一任务的手动请求去重标识。重投时传入相同值，不传则每次独立预约。</param>
    /// <param name="payloadJson">仅覆盖这次执行的 JSON 参数，空引用表示沿用任务配置。</param>
    /// <param name="ct">取消本次请求的等待。已受理的预约请通过 CancelExecutionAsync 取消。</param>
    /// <returns>可用于查询、取消的执行标识。</returns>
    Task<Guid> TriggerAfterAsync(Guid jobId, TimeSpan delay, Guid? requestId = null, string? payloadJson = null,
        CancellationToken ct = default) => throw new NotSupportedException("当前调度器不支持延迟执行。");

    /// <summary>通过已注册的处理器类型预约一次业务操作。首次受理时自动创建可复用的任务，参数仅属于本次执行。</summary>
    /// <typeparam name="TJob">自动扫描或手动注册的处理器。</typeparam>
    /// <param name="delay">从受理起等待的整数秒，范围为 1 秒至 3650 天。</param>
    /// <param name="payload">可序列化的业务参数，省略时使用任务默认参数。</param>
    /// <param name="requestId">同一任务内稳定的业务请求标识，重投返回原执行标识。</param>
    /// <param name="jobKey">可选的共享任务标识，默认使用处理器标识。</param>
    /// <param name="ct">取消本次调用的等待，已受理的预约须按执行标识取消。</param>
    /// <returns>可用于查询和取消的执行标识。</returns>
    Task<Guid> ScheduleAfterAsync<TJob>(TimeSpan delay, object? payload = null, Guid? requestId = null,
        string? jobKey = null, CancellationToken ct = default) where TJob : class, IScheduledJob
        => throw new NotSupportedException("当前调度器不支持按处理器类型预约执行。");

    /// <summary>按业务截止时刻预约一次执行。若消息送达时已经过期，直接进入到期处理，不重新开始计时。</summary>
    /// <typeparam name="TJob">自动扫描或手动注册的处理器。</typeparam>
    /// <param name="dueAt">带偏移量的业务截止时刻，内部保存为 UTC。</param>
    /// <param name="payload">可序列化的业务参数，省略时使用任务默认参数。</param>
    /// <param name="requestId">业务请求标识，与同一任务的相对延迟预约共用去重范围。</param>
    /// <param name="jobKey">共享任务标识，默认使用处理器标识。</param>
    /// <param name="ct">取消本次调用的等待。</param>
    /// <returns>可用于查询和取消的执行标识。</returns>
    Task<Guid> ScheduleAtAsync<TJob>(DateTimeOffset dueAt, object? payload = null, Guid? requestId = null,
        string? jobKey = null, CancellationToken ct = default) where TJob : class, IScheduledJob
        => throw new NotSupportedException("当前调度器不支持按处理器类型预约执行。");

    /// <summary>一次创建任务和首条调度规则。重复声明相同计划时保留原游标、执行次数和暂停状态，冲突时拒绝覆盖。</summary>
    /// <typeparam name="TJob">自动扫描或手动注册的处理器。</typeparam>
    /// <param name="jobKey">稳定的任务标识。同一处理器可使用不同标识创建多份计划。</param>
    /// <param name="trigger">一次性、Cron、固定频率、固定延迟、事件、成功依赖或自定义规则。</param>
    /// <param name="payload">写入任务定义、供各次执行使用的默认参数。</param>
    /// <param name="name">首次创建时的任务显示名称，不覆盖面板中的后续改名。</param>
    /// <param name="group">首次创建时的任务分组。</param>
    /// <param name="ct">取消本次调用的等待。</param>
    /// <returns>用于调整任务状态和增减触发器的任务记录。</returns>
    Task<JobRecord> ScheduleAsync<TJob>(string jobKey, TriggerDefinition trigger, object? payload = null,
        string? name = null, string group = "default", CancellationToken ct = default) where TJob : class, IScheduledJob
        => throw new NotSupportedException("当前调度器不支持按处理器类型创建计划。");
    Task<IReadOnlyList<Guid>> PublishEventAsync(string eventKey, Guid eventId, CancellationToken ct = default);
    Task<ExecutionRecord> CancelExecutionAsync(Guid executionId, CancellationToken ct = default);
    Task<IReadOnlyList<JobRecord>> ListJobsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<TriggerRecord>> ListTriggersAsync(Guid jobId, CancellationToken ct = default);
    Task<ExecutionRecord?> GetExecutionAsync(Guid executionId, CancellationToken ct = default);
    Task<IReadOnlyList<ExecutionRecord>> GetHistoryAsync(Guid? jobId = null, int limit = 100, CancellationToken ct = default);
    Task<SchedulerSnapshot> GetSnapshotAsync(CancellationToken ct = default);
}

public sealed record StoreSnapshot(IReadOnlyList<JobRecord> Jobs, IReadOnlyList<TriggerRecord> Triggers,
    IReadOnlyList<ExecutionRecord> ActiveExecutions, IReadOnlyList<WorkflowRecord>? Workflows = null);

/// <summary>一个变更集必须原子提交；新实体版本为 1，更新时必须校验旧版本。</summary>
public sealed record StoreChange(IReadOnlyList<JobRecord>? Jobs = null,
    IReadOnlyList<TriggerRecord>? Triggers = null, IReadOnlyList<ExecutionRecord>? Executions = null, IReadOnlyList<ManagementEntry>? Entries = null, WorkflowRecord? Workflow = null)
{
    /// <summary>有变更时与任务版本一并落库，避免重命名后目录和成员不一致。</summary>
    public ConsoleState? Console { get; init; }
    internal EventEnvelope? Delivery { get; init; }
}

/// <summary>单调度所有者。提交结果不确定时必须抛异常，调度器停止派发并等待从持久化恢复。</summary>
public interface ISchedulerStore : IAsyncDisposable
{
    Task<StoreSnapshot> OpenAsync(CancellationToken ct);
    Task CommitAsync(StoreChange change, CancellationToken ct);
    Task<ExecutionRecord?> FindExecutionAsync(Guid id, CancellationToken ct);
    Task<ExecutionRecord?> FindByFireKeyAsync(string key, CancellationToken ct);
    Task<IReadOnlyList<ExecutionRecord>> HistoryAsync(Guid? jobId, int limit, CancellationToken ct);
}

/// <summary>引擎只通过本接口访问时间队列。实现必须在单写者上下文中按到期时间升序返回。</summary>
public readonly record struct ScheduledTimer(Guid Id, long Version, bool Retry, DateTimeOffset AtUtc)
{
    // 保留原有构造签名。首次延迟唤醒按执行 ID 查找，不消耗重试次数。
    public bool Delayed { get; init; }
}
public interface ISchedulerTimerQueue
{
    int Count { get; }
    void Enqueue(ScheduledTimer timer);
    bool TryPeek(out ScheduledTimer timer);
    bool TryDequeue(out ScheduledTimer timer);
    void Clear();
}
