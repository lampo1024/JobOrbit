using System.Collections.Immutable;
using System.Text.Json;

namespace JobOrbit;

public enum JobStatus { Active, Paused, Deleted }
public enum TriggerKind { Once, Cron, FixedRate, FixedDelay, Event, Custom, AfterSuccess }
public enum TriggerStatus { Active, Paused, Deleted }
public enum MisfirePolicy { Skip, FireOnce, FireLatest, FireAll, FireLimited }
public enum ConcurrencyPolicy { AllowConcurrent, DisallowConcurrent, QueueIfRunning, SkipIfRunning, LimitedConcurrent, ReplaceRunning }
// 存储层以数字持久化执行状态，新增状态只能追加，避免改变旧记录的含义。
public enum ExecutionStatus { Pending, Running, RetryWaiting, Succeeded, Failed, Cancelled, DeadLetter, Skipped, Delayed = 8 }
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
    /// <summary>按固定时间间隔推进计划，上一轮执行耗时不改变下一次计划点。</summary>
    /// <param name="interval">1 秒至 3650 天之间的整数秒。</param><param name="start">可选的首个计划时间。</param>
    /// <returns>供调度器创建或更新的固定频率规则。</returns>
    public static TriggerDefinition Rate(TimeSpan interval, DateTimeOffset? start = null) => Rate(WholeSeconds(interval), start);
    /// <summary>每次执行结束后再等待指定时长，适合不能重叠的周期性处理。</summary>
    /// <param name="interval">1 秒至 3650 天之间的整数秒。</param><param name="start">可选的首次执行时间。</param>
    /// <returns>供调度器创建或更新的固定延迟规则。</returns>
    public static TriggerDefinition Delay(TimeSpan interval, DateTimeOffset? start = null) => Delay(WholeSeconds(interval), start);

    /// <summary>定时规则与延迟预约按整秒存储，禁止截断小数秒使任务提前执行。</summary>
    /// <param name="interval">业务要求的实际等待时长。</param><returns>可存储的整数秒。</returns>
    internal static int WholeSeconds(TimeSpan interval)
    {
        if (interval < TimeSpan.FromSeconds(1) || interval > TimeSpan.FromDays(3650) || interval.Ticks % TimeSpan.TicksPerSecond != 0)
            throw new SchedulerValidationException("时间间隔须为 1 秒至 3650 天之间的整数秒。");
        return (int)(interval.Ticks / TimeSpan.TicksPerSecond);
    }
    public static TriggerDefinition OnEvent(string key) => new(TriggerKind.Event, EventKey: key);
    public static TriggerDefinition AfterSuccess(string sourceJobKey) => new(TriggerKind.AfterSuccess, EventKey: sourceJobKey);
}

/// <summary>触发器本地日历。排除日期优先于补班，工作日开关只覆盖配置的法定休息日和补班日。</summary>
public sealed record ScheduleCalendar(bool Workdays = false, DateOnly[]? Holidays = null, DateOnly[]? ExtraWorkdays = null,
    DateOnly[]? Excluded = null, TimeOnly? Open = null, TimeOnly? Close = null);

public sealed record JobRecord(Guid Id, long Version, JobDefinition Definition, JobStatus Status,
    DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string? PauseReason = null)
{
    // 仅由调度器创建，不能通过客户端提交的 JobDefinition 把普通任务变成共享预约任务。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HttpReservationsOnly { get; init; }
}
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
    /// <summary>可供业务对账的引用，不从任务参数推断。</summary>
    public BusinessReference? Business { get; init; }
    /// <summary>改期与撤销凭据随预约保存，兼容旧快照。</summary>
    public ImmutableList<ReservationReceipt> ReservationChanges { get; init; } = [];
    // 仅查询运行中的执行详情时附加实时报告；终态报告归入各次尝试。
    public AttemptReport? LiveReport { get; init; }
    public DateTimeOffset? EnqueuedAtUtc { get; init; }
    public DateTimeOffset? AttemptDueAtUtc { get; init; }
    // 等待结束后仍需在历史记录中区分立即执行和延迟执行。
    public int? DelaySeconds { get; init; }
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

    /// <summary>读取本次执行的业务参数，使用与类型化调度入口一致的 JSON 约定。缺少参数时拒绝执行业务操作。</summary>
    /// <typeparam name="T">业务命令或参数类型。</typeparam><returns>从执行快照反序列化的非空参数。</returns>
    public T GetPayload<T>() where T : notnull
    {
        if (PayloadJson is null || JsonSerializer.Deserialize<T>(PayloadJson, JsonSerializerOptions.Web) is not { } payload)
            throw new SchedulerValidationException("本次执行缺少业务参数。");
        return payload;
    }
}

public sealed record SchedulerSnapshot(int Jobs, int Triggers, int Pending, int Running,
    int RetryWaiting, int HeapEntries, DateTimeOffset? NextWakeAtUtc, int MaxWorkers = 0, int PendingLimit = 0)
{
    // 分组账号也要知道任务排队的原因及可用操作，不需要授予读取完整配置的权限。
    public bool DispatchEnabled { get; init; } = true;
    public bool ManualRunsEnabled { get; init; } = true;
    /// <summary>尚未到期的延迟执行数，占用未完成名额，不占用运行槽或就绪队列。</summary>
    public int Delayed { get; init; }
    // 任务列表首次读取全部计数，事件流只发送本批次涉及的任务，避免每次推送携带整个字典。
    internal IReadOnlyDictionary<Guid, int> DelayedByJob { get; init; } = System.Collections.Immutable.ImmutableDictionary<Guid, int>.Empty;

    // 只传正在占用工作槽的任务。一个任务可并行运行多个实例，单个实例结束不能提前熄灭指示器。
    public IReadOnlyDictionary<Guid, int> RunningByJob { get; init; } = new Dictionary<Guid, int>();
}

public sealed class SchedulerValidationException(string message) : Exception(message)
{
    /// <summary>容量或可用性拒绝的稳定原因码，供调用方识别暂时不可用。</summary>
    public string? Code { get; init; }
    /// <summary>建议最早重试间隔。为空表示需要先处理配置或人工核对。</summary>
    public int? RetryAfterSeconds { get; init; }
}
