namespace JobOrbit;

/// <summary>由控制台保存的完整保留策略。零天表示跳过该分类，关闭总开关时保留各项设置。</summary>
public sealed record RetentionPolicy
{
    public required bool Enabled { get; init; }
    public required bool Archive { get; init; }
    public required int IntervalHours { get; init; }
    public required int Success { get; init; }
    public required int Failure { get; init; }
    public required int DeadLetter { get; init; }
    public required int Other { get; init; }
    public required int Logs { get; init; }
    public required int Audit { get; init; }
    public required int Alerts { get; init; }
    /// <summary>归档副本从写入冷表时起保留的天数，零为永久。</summary>
    public int ArchiveCopies { get; init; }
    /// <summary>全部目标都已入队后保留事件回执的天数，过期后相同事件可以再次发布。</summary>
    public int EventReceipts { get; init; }
    /// <summary>成功工作流实例按完成时间保留，模板、运行中和失败实例不会被删除。</summary>
    public int WorkflowRuns { get; init; }
    /// <summary>运维事件按写入时间单独过期。零表示永久保留。</summary>
    public int OperationLogs { get; init; }
    /// <summary>仅影响管理端手动保存的空间测量，不触碰表本身。</summary>
    public int SpaceSamples { get; init; }
}

/// <summary>一次分类清理的实际范围，日志按涉及的执行记录数统计，告警按消息数统计。</summary>
public sealed record MaintenanceItem(HistoryCategory Category, int Days, DateTimeOffset BeforeUtc, bool Archive, long Count);

/// <summary>控制台仅保存最近的清理结果，不保存任何被清理的日志、请求或消息原文。</summary>
public sealed record MaintenanceRun(DateTimeOffset StartedAtUtc, DateTimeOffset FinishedAtUtc, string Actor,
    bool Automatic, bool Success, IReadOnlyList<MaintenanceItem> Items)
{
    /// <summary>与两条操作审计、实时进度和节点工作日志共用的标识。</summary>
    public Guid? RunId { get; init; }
    /// <summary>执行期间有任务唤醒，本轮已把资源让回调度器。</summary>
    public bool Paused { get; init; }
    /// <summary>仍需在下一次空闲检查继续处理。</summary>
    public bool HasMore { get; init; }
}

/// <summary>数据维护清单中的一张物理表或内存集合，只返回名称和总行数，不携带业务内容。</summary>
/// <param name="Name">存储提供的表名或集合标识。</param>
/// <param name="Rows">包括受保护记录的实际总行数，过期数量另由清理预览计算。</param>
public sealed record MaintenanceTable(string Name, long Rows);

/// <summary>由存储在同一读取快照中统计，供控制台区分表总量与可清理范围。</summary>
/// <param name="SampledAtUtc">开始统计的时间。</param>
/// <param name="Tables">当前调度器管理的表或集合。</param>
public sealed record MaintenanceInventory(DateTimeOffset SampledAtUtc, IReadOnlyList<MaintenanceTable> Tables);

/// <summary>供管理接口按需读取表清单的可选能力，第三方存储可以独立于分类清理协议实现。</summary>
public interface IMaintenanceInventory
{
    /// <summary>只统计调度器自身的数据，避免展示同库的其他业务表。</summary>
    /// <param name="ct">管理请求的取消令牌。</param>
    /// <returns>包含零行表的统计快照。</returns>
    Task<MaintenanceInventory> ReadInventoryAsync(CancellationToken ct);
}
