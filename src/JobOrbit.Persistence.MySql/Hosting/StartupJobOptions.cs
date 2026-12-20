using Microsoft.Extensions.Configuration;

namespace JobOrbit;

/// <summary>把配置文件的初始任务转换为 SchedulerBuilder 使用的定义，不把配置文件当成持续覆盖面板的来源。</summary>
internal sealed class StartupJobOptions
{
    public string Key { get; set; } = "";
    public string? HandlerKey { get; set; }
    public string? Name { get; set; }
    public string Group { get; set; } = "default";
    public string? PayloadJson { get; set; }
    public ConcurrencyPolicy Concurrency { get; set; } = ConcurrencyPolicy.DisallowConcurrent;
    public int MaxConcurrency { get; set; } = 1;
    public int TimeoutSeconds { get; set; } = 1800;
    public RetryPolicy? Retry { get; set; }
    public JobAlerts? Alerts { get; set; }
    public string[] Tags { get; set; } = [];
    public string? Owner { get; set; }
    public int Priority { get; set; }
    public string? Cron { get; set; }
    public string TimeZoneId { get; set; } = "Asia/Shanghai";
    public long? IntervalSeconds { get; set; }
    public TriggerDefinition? Trigger { get; set; }

    /// <summary>校验互斥的快捷规则，复杂调度可直接提供 TriggerDefinition。</summary>
    /// <param name="builder">宿主共用的调度器构建器。</param>
    /// <param name="entry">Jobs 数组中的一个配置节。</param>
    internal static void Register(SchedulerBuilder builder, IConfigurationSection entry)
    {
        var job = entry.Get<StartupJobOptions>(o => o.ErrorOnUnknownConfiguration = true);
        if (job == null || string.IsNullOrWhiteSpace(job.Key))
            throw new InvalidOperationException($"{entry.Path} 缺少任务 Key。");
        if ((job.Cron != null ? 1 : 0) + (job.IntervalSeconds.HasValue ? 1 : 0) + (job.Trigger != null ? 1 : 0) > 1)
            throw new InvalidOperationException($"{entry.Path} 的 Cron、IntervalSeconds 和 Trigger 只能指定一种。");
        var trigger = job.Cron != null ? TriggerDefinition.Daily(job.Cron, job.TimeZoneId)
            : job.IntervalSeconds is { } seconds ? TriggerDefinition.Rate(seconds) : job.Trigger;
        builder.DeclareStartupJob(new(job.Key, job.HandlerKey ?? job.Key, job.Name, job.Group, job.PayloadJson,
            job.Concurrency, job.MaxConcurrency, job.TimeoutSeconds, job.Retry, job.Alerts)
        {
            Tags = [.. job.Tags], Owner = job.Owner, Priority = job.Priority
        }, trigger, "配置");
    }
}
