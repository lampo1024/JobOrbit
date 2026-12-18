namespace JobOrbit;

/// <summary>任务组的共享并发上限与专属槽位。专属槽位包含在组上限和全局 Worker 总数中。</summary>
public sealed class WorkerGroupOptions
{
    public int MaxConcurrency { get; set; }
    public int ReservedWorkers { get; set; }
}

/// <summary>由宿主配置并在调度器启动前校验的调度、告警和清理选项。</summary>
public sealed class SchedulerOptions
{
    /// <summary>普通 Worker 默认等待恢复完成，嵌入业务宿主时可设为 false 让宿主先启动。内置面板始终后台恢复。</summary>
    public bool WaitForStartup { get; set; } = true;
    /// <summary>启动工作日志的独立持久目录。内置面板默认复用管理员私有目录，其他宿主可按需配置。</summary>
    public string? WorkLogDirectory { get; set; }
    /// <summary>每个调度节点的实时日志容量，按单条事件计数。管理端可以在线修改。</summary>
    public int ExecutionLogCapacity { get; set; } = 300;
    // 默认延续原有行为。受管宿主也可从启动配置指定默认开关。
    public bool DispatchEnabled { get; set; } = true;
    public bool ManualRunsEnabled { get; set; } = true;
    public bool PriorityEnabled { get; set; } = true;
    public bool NotificationsEnabled { get; set; } = true;
    // 零保留既有不设限行为。容量包括等待重试的记录，避免重试重新入队突破上限。
    public int PendingLimit { get; set; }
    /// <summary>休眠预约上限，0 沿用总容量。</summary>
    public int ReservationLimit { get; set; }
    /// <summary>仅供指定组即时任务使用的共享预留名额，休眠预约不能使用。</summary>
    public int ReservedPending { get; set; }
    public string[] CriticalGroups { get; set; } = [];
    /// <summary>阻止过多已到期的预约同时占用就绪队列。0 沿用原策略。</summary>
    public int ReservationReadyLimit { get; set; }
    /// <summary>内存去重凭据数量预算，达到后拒绝新请求，保留原凭据。</summary>
    public int MemoryKeyLimit { get; set; }
    /// <summary>内存模式可靠事件最多保留的目标快照数，超限后拒绝新的事件 ID。</summary>
    public int MemoryEventLimit { get; set; } = 1000;
    /// <summary>清理执行正文后的去重保留天数，默认永久保留。只影响此后清理的记录。</summary>
    public int RetiredKeyDays { get; set; }
    public int PauseAfterFailures { get; set; }
    public bool SkipOnOverflow { get; set; }
    public int MaxWorkers { get; set; } = 8;
    // 0 表示不限制派发频率，停机宽限期为 0 时沿用立即发起取消的行为。
    public int DispatchesPerSecond { get; set; }
    public int DrainTimeoutSeconds { get; set; }
    public Dictionary<string, WorkerGroupOptions> WorkerGroups { get; set; } = new(StringComparer.Ordinal);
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
    /// <summary>显式启用冷热分层预设。旧安装默认维持原有保留承诺，面板配置优先。</summary>
    public bool AutomaticTiering { get; set; }
    /// <summary>最后一个处理器退出后等待的安静时间。即使设置为零仍会检查就绪任务与即将到期的计划。</summary>
    public int MaintenanceIdleSeconds { get; set; } = 5;
    /// <summary>可选低峰窗口的当地起点，需和终点同时配置，允许跨午夜。</summary>
    public TimeOnly? MaintenanceWindowStart { get; set; }
    public TimeOnly? MaintenanceWindowEnd { get; set; }
    public string MaintenanceTimeZone { get; set; } = TimeZoneInfo.Local.Id;
    public int HistoryRetentionDays { get; set; }
    // 启用后首次等待一分钟，之后从上轮结束时起按此间隔调度。
    public int MaintenanceIntervalHours { get; set; } = 24;
    /// <summary>单个维护事务的最大行数。大请求体场景可调小。</summary>
    public int MaintenanceBatchSize { get; set; } = 500;
    /// <summary>每类自动清理单轮最多处理的批数，仍有积压时短暂退让再继续。</summary>
    public int MaintenanceMaxBatches { get; set; } = 64;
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
        if (MemoryEventLimit < 1 || RetiredKeyDays is < 0 or > 36500 || ReservationLimit < 0 || ReservationReadyLimit < 0 || MemoryKeyLimit < 0 ||
            CriticalGroups == null || ReservedPending < 0 || ReservedPending > 0 && (PendingLimit <= ReservedPending || CriticalGroups.Length == 0) ||
            CriticalGroups.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("请检查预约配额、关键分组与预留名额，预留量必须小于总容量。");
        if (ExecutionLogCapacity is < 1 or > 5000)
            throw new ArgumentException("实时执行日志保留条数应为 1 至 5000。");
        if (WorkLogDirectory != null && !Path.IsPathFullyQualified(WorkLogDirectory))
            throw new ArgumentException("WorkLogDirectory 必须是当前实例独占的绝对路径。");
        if (DispatchesPerSecond is < 0 or > 100000 || DrainTimeoutSeconds is < 0 or > 3600)
            throw new ArgumentException("每秒派发上限应为 0 至 100000，停机宽限期应为 0 至 3600 秒。");
        // 至少保留一个共享槽位，避免未配置专属额度的任务永久排队。
        if (WorkerGroups.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Key.Length > 100 || p.Value == null ||
            p.Value.MaxConcurrency < 0 || p.Value.MaxConcurrency > MaxWorkers || p.Value.ReservedWorkers < 0 ||
            p.Value.MaxConcurrency > 0 && p.Value.ReservedWorkers > p.Value.MaxConcurrency) ||
            WorkerGroups.Sum(p => (long)p.Value.ReservedWorkers) >= MaxWorkers)
            throw new ArgumentException("分组并发和专属槽位应在 Worker 总量内，并留出至少一个共享槽位。");
        if (SensitiveFields.Length > 128 || SensitiveFields.Any(f => string.IsNullOrWhiteSpace(f) || f.Length > 100 || !f.Any(char.IsLetterOrDigit)))
            throw new ArgumentException("请检查额外脱敏字段。");
        foreach (var channel in Channels) channel.Validate();
        if (Channels.Select(c => c.Name).Distinct().Count() != Channels.Length || AlertQueueThreshold < 0 || AlertDelaySeconds < 0 ||
            AlertNoSuccessMinutes < 0 || QuietStart.HasValue != QuietEnd.HasValue ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(AlertTimeZone, out _)) throw new ArgumentException("告警渠道、阈值或静默时段无效。");
        if (MaintenanceIdleSeconds is < 0 or > 3600 ||
            MaintenanceWindowStart.HasValue != MaintenanceWindowEnd.HasValue ||
            MaintenanceWindowStart.HasValue && MaintenanceWindowStart == MaintenanceWindowEnd ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(MaintenanceTimeZone, out _))
            throw new ArgumentException("请检查维护空闲秒数、时区和低峰时间窗。");
        if (MaintenanceBatchSize is < 1 or > 500 || MaintenanceMaxBatches is < 1 or > 10000)
            throw new ArgumentException("单批维护行数应为 1 至 500，每类每轮清理批数应为 1 至 10000。");
        if (MaintenanceIntervalHours is < 1 or > 168)
            throw new ArgumentException("自动清理间隔应为 1 至 168 小时。");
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
