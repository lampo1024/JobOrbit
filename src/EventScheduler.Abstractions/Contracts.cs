namespace EventScheduler;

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
    Task<JobRecord> RegisterAsync(JobDefinition definition, TriggerDefinition? trigger = null, CancellationToken ct = default);
    Task<JobRecord> UpdateJobAsync(Guid jobId, JobDefinition definition, CancellationToken ct = default);
    Task<JobRecord> SetJobStatusAsync(Guid jobId, JobStatus status, CancellationToken ct = default);
    Task<TriggerRecord> AddTriggerAsync(Guid jobId, TriggerDefinition definition, CancellationToken ct = default);
    Task<TriggerRecord> UpdateTriggerAsync(Guid triggerId, TriggerDefinition definition, CancellationToken ct = default);
    Task<TriggerRecord> SetTriggerStatusAsync(Guid triggerId, TriggerStatus status, CancellationToken ct = default);
    Task<Guid> TriggerNowAsync(Guid jobId, Guid? requestId = null, CancellationToken ct = default);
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
}

/// <summary>单调度所有者。写入或提交结果不确定时必须抛异常，由宿主停止并从持久化恢复。</summary>
public interface ISchedulerStore : IAsyncDisposable
{
    Task<StoreSnapshot> OpenAsync(CancellationToken ct);
    Task CommitAsync(StoreChange change, CancellationToken ct);
    Task<ExecutionRecord?> FindExecutionAsync(Guid id, CancellationToken ct);
    Task<ExecutionRecord?> FindByFireKeyAsync(string key, CancellationToken ct);
    Task<IReadOnlyList<ExecutionRecord>> HistoryAsync(Guid? jobId, int limit, CancellationToken ct);
}

/// <summary>引擎只通过本接口访问时间队列。实现必须在单写者上下文中按到期时间升序返回。</summary>
public readonly record struct ScheduledTimer(Guid Id, long Version, bool Retry, DateTimeOffset AtUtc);
public interface ISchedulerTimerQueue
{
    int Count { get; }
    void Enqueue(ScheduledTimer timer);
    bool TryPeek(out ScheduledTimer timer);
    bool TryDequeue(out ScheduledTimer timer);
    void Clear();
}
