namespace EventScheduler;

/// <summary>管理端导出白名单。只包含排查执行所需的标识、状态与时间，不包含参数、日志和错误正文。</summary>
public sealed record ExecutionSummary(Guid ExecutionId, Guid JobId, string JobKey, Guid? TriggerId,
    string Status, int Attempts, DateTimeOffset CreatedAtUtc, DateTimeOffset ScheduledAtUtc,
    DateTimeOffset? StartedAtUtc, DateTimeOffset? CompletedAtUtc, long? DurationMs);
