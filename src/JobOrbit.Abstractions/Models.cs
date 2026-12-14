using System.Collections.Immutable;

namespace JobOrbit;

public enum JobStatus { Active, Paused, Deleted }
public enum TriggerKind { Once, Cron, FixedRate, FixedDelay, Event, Custom, AfterSuccess }
public enum TriggerStatus { Active, Paused, Deleted }
public enum MisfirePolicy { Skip, FireOnce, FireLatest, FireAll, FireLimited }
public enum ConcurrencyPolicy { AllowConcurrent, DisallowConcurrent, QueueIfRunning, SkipIfRunning, LimitedConcurrent, ReplaceRunning }
public enum ExecutionStatus { Pending, Running, RetryWaiting, Succeeded, Failed, Cancelled, DeadLetter, Skipped }
public enum AttemptOutcome { Succeeded, Failed, TimedOut, Cancelled, Interrupted }

/// <summary>MaxAttempts 包含第一次执行。延迟采用指数退避，可选随机抖动。</summary>
public sealed record RetryPolicy(int MaxAttempts = 3, int InitialDelaySeconds = 5,
    int MaxDelaySeconds = 300, double JitterRatio = 0.15);

/// <summary>任务级告警覆盖。未设置的任务沿用宿主策略，通道名称只能引用宿主已配置的目标。</summary>
public sealed record JobAlerts(bool Enabled = true, int AfterFailures = 1, int NoSuccessMinutes = 0, int DelaySeconds = 0,
    string? Channel = null, TimeOnly? QuietStart = null, TimeOnly? QuietEnd = null, string TimeZoneId = "Asia/Shanghai");

/// <summary>处理器使用显式注册的稳定 Key；禁止按数据库内容反射加载任意类型。</summary>
public sealed record JobDefinition(string Key, string HandlerKey,
    string? Name = null, string Group = "default", string? PayloadJson = null,
    ConcurrencyPolicy Concurrency = ConcurrencyPolicy.DisallowConcurrent,
    int MaxConcurrency = 1, int TimeoutSeconds = 1800, RetryPolicy? Retry = null, JobAlerts? Alerts = null)
{
    // 保持原构造签名，旧版本存储的任务和重放快照默认没有归属信息，优先级相同。
    public ImmutableList<string> Tags { get; init; } = [];
    public string? Owner { get; init; }
    public int Priority { get; init; }
}

/// <summary>所有绝对时间内部归一化为 UTC；Cron 的时区只参与规则计算。</summary>
public sealed record TriggerDefinition(TriggerKind Kind,
    string? Cron = null, string TimeZoneId = "UTC", DateTimeOffset? StartAtUtc = null,
    long IntervalSeconds = 0, MisfirePolicy Misfire = MisfirePolicy.FireOnce,
    int CatchUpLimit = 10, string? EventKey = null, string? CustomKey = null,
    string? CustomConfigJson = null, string? Name = null, DateTimeOffset? EndAtUtc = null,
    int MaxFires = 0, ScheduleCalendar? Calendar = null)
{
    public static TriggerDefinition Once(DateTimeOffset at) => new(TriggerKind.Once, StartAtUtc: at);
    public static TriggerDefinition Daily(string cron, string zone = "Asia/Shanghai") => new(TriggerKind.Cron, Cron: cron, TimeZoneId: zone);
    public static TriggerDefinition Rate(long seconds, DateTimeOffset? start = null) => new(TriggerKind.FixedRate, StartAtUtc: start, IntervalSeconds: seconds);
    public static TriggerDefinition Delay(long seconds, DateTimeOffset? start = null) => new(TriggerKind.FixedDelay, StartAtUtc: start, IntervalSeconds: seconds);
    public static TriggerDefinition OnEvent(string key) => new(TriggerKind.Event, EventKey: key);
    public static TriggerDefinition AfterSuccess(string sourceJobKey) => new(TriggerKind.AfterSuccess, EventKey: sourceJobKey);
}

/// <summary>触发器本地日历。排除日期优先于补班，工作日开关只覆盖配置的法定休息日和补班日。</summary>
public sealed record ScheduleCalendar(bool Workdays = false, DateOnly[]? Holidays = null, DateOnly[]? ExtraWorkdays = null,
    DateOnly[]? Excluded = null, TimeOnly? Open = null, TimeOnly? Close = null);

public sealed record JobRecord(Guid Id, long Version, JobDefinition Definition, JobStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string? PauseReason = null);
public sealed record TriggerRecord(Guid Id, Guid JobId, long Version, TriggerDefinition Definition,
    TriggerStatus Status, DateTimeOffset? NextAtUtc, Guid? WaitingExecutionId = null,
    DateTimeOffset? PreviousAtUtc = null, long Generation = 1, int Fired = 0, DateTimeOffset? ResumeAtUtc = null);
public sealed record AttemptRecord(int Number, DateTimeOffset StartedAtUtc, DateTimeOffset FinishedAtUtc,
    AttemptOutcome Outcome, string? Error, AttemptReport? Report = null)
{
    // 结构化字段随尝试保存，聚合无需解析可能含敏感信息的异常或响应正文。
    public string? FailureKind { get; init; }
    public int? HttpStatusCode { get; init; }
    // 派发时间沿用 StartedAtUtc。旧记录不推测入队时间，避免把重试休眠算入排队。
    public DateTimeOffset? EnqueuedAtUtc { get; init; }
    public DateTimeOffset? PlannedAtUtc { get; init; }
    public string? TraceId { get; init; }
    public string? StackTrace { get; init; }
}

/// <summary>执行快照：修改任务不改变已接受执行的处理器、参数、重试及超时设置。</summary>
public sealed record ExecutionRecord(Guid Id, Guid JobId, Guid? TriggerId, long Version,
    string FireKey, JobDefinition Snapshot, DateTimeOffset ScheduledAtUtc,
    DateTimeOffset CreatedAtUtc, ExecutionStatus Status,
    int Attempt = 0, DateTimeOffset? StartedAtUtc = null, DateTimeOffset? CompletedAtUtc = null,
    DateTimeOffset? NextRetryAtUtc = null, bool CancelRequested = false,
    string? Error = null, ImmutableArray<AttemptRecord> Attempts = default)
{
    // 仅查询运行中的执行详情时附加实时报告；终态报告归入各次尝试。
    public AttemptReport? LiveReport { get; init; }
    public DateTimeOffset? EnqueuedAtUtc { get; init; }
    public DateTimeOffset? AttemptDueAtUtc { get; init; }
    // 补跑批次约束随执行快照持久化，重启或跨重试后继续按相同顺序派发。
    public Guid? WorkflowId { get; init; }
    public string? NodeKey { get; init; }
    public Guid? BatchId { get; init; }
    public int BatchLimit { get; init; }
    // 清理部分历史后仍可区分原始计划量与可查看的执行数。旧记录未保存该值。
    public int? BatchSize { get; init; }
    public DeadLetterReview? Review { get; init; }
    // 仅在列表压缩尝试明细时填入，便于区分超时和其他失败。
    public AttemptOutcome? LastOutcome { get; init; }
    // 仅管理端列表和推送投影使用。压缩尝试明细前计算，避免把最后一次耗时误作累计占用。
    public string? FailureKind { get; init; }
    public long? WorkMs { get; init; }
    public long? RetryWorkMs { get; init; }
    // 统一按最后一次尝试计算，排除排队、重试间隔和未完成记录。
    public long? DurationMs => CompletedAtUtc is { } finish && StartedAtUtc is { } start
        ? Math.Max(0, (finish - start).Ticks / TimeSpan.TicksPerMillisecond) : null;
    public bool IsTerminal => Status is ExecutionStatus.Succeeded or ExecutionStatus.Failed
        or ExecutionStatus.Cancelled or ExecutionStatus.DeadLetter or ExecutionStatus.Skipped;
}

/// <summary>死信处理结论与后续执行关联保存在源记录，不修改原失败结果。</summary>
public sealed record DeadLetterReview(string State, string Note, DateTimeOffset UpdatedAtUtc, Guid? ReplayId = null);

public sealed record JobExecutionContext(Guid ExecutionId, Guid JobId, Guid? TriggerId,
    string JobKey, string FireKey, DateTimeOffset ScheduledAtUtc, DateTimeOffset StartedAtUtc,
    int Attempt, string? PayloadJson)
{
    /// <summary>处理器可在这里记录进度和业务结果，由调度器随尝试一起保存。</summary>
    public JobJournal Journal { get; init; } = new(TimeProvider.System);
}

public sealed record SchedulerSnapshot(int Jobs, int Triggers, int Pending, int Running,
    int RetryWaiting, int HeapEntries, DateTimeOffset? NextWakeAtUtc, int MaxWorkers = 0, int PendingLimit = 0)
{
    // 分组账号也要知道任务排队的原因及可用操作，不需要授予读取完整配置的权限。
    public bool DispatchEnabled { get; init; } = true;
    public bool ManualRunsEnabled { get; init; } = true;

    // 只传正在占用工作槽的任务。一个任务可并行运行多个实例，单个实例结束不能提前熄灭指示器。
    public IReadOnlyDictionary<Guid, int> RunningByJob { get; init; } = new Dictionary<Guid, int>();
}

public sealed class SchedulerValidationException(string message) : Exception(message);
