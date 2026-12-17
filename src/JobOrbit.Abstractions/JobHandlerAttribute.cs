namespace JobOrbit;

/// <summary>
/// 为自动发现的 IScheduledJob 指定稳定标识。提供 Cron 或间隔时，调度器首次启动还会创建同名任务。
/// </summary>
/// <param name="key">任务定义引用的处理器标识，不随类名重构改变。</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class JobHandlerAttribute(string key) : Attribute
{
    public string Key { get; } = key;
    public string? Cron { get; set; }
    public string TimeZoneId { get; set; } = "Asia/Shanghai";
    public long IntervalSeconds { get; set; }
}

/// <summary>从 JobOrbit 自动发现中排除该类，允许宿主继续显式注册它。</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class JobOrbitIgnoreAttribute : Attribute;
