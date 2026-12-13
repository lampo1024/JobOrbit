namespace EventScheduler;

public sealed class SchedulerOptions
{
    // 零保留既有不设限行为。容量包括等待重试的记录，避免重试重新入队突破上限。
    public int PendingLimit { get; set; }
    public int PauseAfterFailures { get; set; }
    public bool SkipOnOverflow { get; set; }
    public int MaxWorkers { get; set; } = 8;
    public int CommandCapacity { get; set; } = 2048;
    public int CommandBatchSize { get; set; } = 64;
    public int DueBatchSize { get; set; } = 64;
    public TimeSpan MisfireThreshold { get; set; } = TimeSpan.FromSeconds(30);
    // 只在本地重新读取墙上时钟，不扫描数据库；处理 NTP/手工校时和长延迟限制。
    public TimeSpan MaxClockWait { get; set; } = TimeSpan.FromMinutes(1);
    // 默认停用清理。启用后每天按完成时间分批处理终态历史。
    // 配置分类保留后，未指定的执行类型沿用全局值。显式零表示不清理该类型。
    public Dictionary<HistoryCategory, int> Retention { get; set; } = new();
    public bool ArchiveHistory { get; set; }
    public int HistoryRetentionDays { get; set; }
    public int AlertAfterFailures { get; set; } = 1;
    public int AlertCooldownMinutes { get; set; } = 15;
    public int SlowExecutionSeconds { get; set; }
    /// <summary>追加到任务参数、请求、结果、日志及异常的统一脱敏字段列表。</summary>
    public string[] SensitiveFields { get; set; } = [];
    public AlertChannel[] Channels { get; set; } = [];
    public int AlertQueueThreshold { get; set; }
    public int AlertDelaySeconds { get; set; }
    public int AlertNoSuccessMinutes { get; set; }
    public TimeOnly? QuietStart { get; set; }
    public TimeOnly? QuietEnd { get; set; }
    public string AlertTimeZone { get; set; } = "Asia/Shanghai";
    public string? AlertWebhook { get; set; }
    internal void Validate()
    {
        if (SensitiveFields.Length > 128 || SensitiveFields.Any(f => string.IsNullOrWhiteSpace(f) || f.Length > 100 || !f.Any(char.IsLetterOrDigit)))
            throw new ArgumentException("请检查额外脱敏字段。");
        foreach (var channel in Channels) channel.Validate();
        if (Channels.Select(c => c.Name).Distinct().Count() != Channels.Length || AlertQueueThreshold < 0 || AlertDelaySeconds < 0 ||
            AlertNoSuccessMinutes < 0 || QuietStart.HasValue != QuietEnd.HasValue ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(AlertTimeZone, out _)) throw new ArgumentException("告警渠道、阈值或静默时段无效。");
        if (Retention.Any(p => !Enum.IsDefined(p.Key) || p.Key == HistoryCategory.All || p.Value is < 0 or > 36500))
            throw new ArgumentException("分类保留配置无效。");
        if (PendingLimit < 0 || PauseAfterFailures < 0 || HistoryRetentionDays is < 0 or > 36500 || AlertAfterFailures < 1 || AlertCooldownMinutes is < 0 or > 43200
            || SlowExecutionSeconds < 0) throw new ArgumentException("清理或告警配置无效。");
        if (!string.IsNullOrWhiteSpace(AlertWebhook) && (!Uri.TryCreate(AlertWebhook, UriKind.Absolute, out var target)
            || target.Scheme is not ("http" or "https") || target.UserInfo.Length > 0))
            throw new ArgumentException("请配置有效的告警 Webhook。");
        if (MaxWorkers is < 1 or > 1024 || CommandCapacity is < 1 or > 1_000_000 ||
            CommandBatchSize is < 1 or > 4096 || DueBatchSize is < 1 or > 4096 ||
            MisfireThreshold < TimeSpan.Zero || MaxClockWait <= TimeSpan.Zero || MaxClockWait > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(nameof(SchedulerOptions));
    }
}
