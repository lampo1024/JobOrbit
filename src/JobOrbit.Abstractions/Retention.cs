namespace JobOrbit;

/// <summary>分类保留以完成时间计算。死信只有人工标记完成后才能按分类清理。</summary>
public enum HistoryCategory { All, Success, Failure, DeadLetter, Other, Logs, Audit, Alerts, ArchiveCopies, EventReceipts, WorkflowRuns, OperationLogs, SpaceSamples }

/// <summary>支持按告警产生时间移除过期消息及关联确认记录的分类存储。旧版第三方实现不自动启用该能力。</summary>
public interface IAlertMaintenance : IHistoryMaintenance { }

/// <summary>存储提供的估算值，按表区分数据与索引。</summary>
public sealed record StorageFootprint(string Name, long Rows, long Bytes, long IndexBytes);

/// <summary>实现分类和归档能力的存储，无需改变原历史查询协议。</summary>
public interface IHistoryMaintenance
{
    /// <summary>处理一个有限批次，移除执行时同步保留去重键。</summary>
    /// <param name="before">截止时间。</param><param name="batch">零仅预估。</param><param name="category">目标分类。</param>
    /// <param name="archive">是否先归档明细。</param><param name="ct">取消令牌。</param><returns>符合条件的记录数。</returns>
    Task<long> MaintainAsync(DateTimeOffset before, int batch, HistoryCategory category, bool archive, CancellationToken ct);
    /// <summary>按执行标识查询归档副本。</summary>
    /// <param name="id">原执行标识。</param><param name="ct">取消令牌。</param><returns>归档执行或空。</returns>
    Task<ExecutionRecord?> ArchivedAsync(Guid id, CancellationToken ct);
    /// <summary>返回存储提供的空间估计。</summary>
    /// <param name="ct">取消令牌。</param><returns>按表列出的估算。</returns>
    Task<StorageFootprint[]> SpaceAsync(CancellationToken ct);
}
