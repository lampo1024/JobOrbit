namespace EventScheduler;

/// <summary>管理审计和配置历史共用的追加记录。配置快照在引擎侧保护，禁止管理 API 直接序列化密文。</summary>
public sealed record ManagementEntry(Guid Id, DateTimeOffset AtUtc, string Actor, string Action, Guid? Target,
    bool Success, string? Reason = null, long? Version = null, [property: System.Text.Json.Serialization.JsonIgnore] string? ProtectedConfig = null, bool Acknowledged = false);

/// <summary>由内存和 MySQL 存储实现的管理记录查询。写入与配置共享 StoreChange 事务。</summary>
public interface IManagementHistory
{
    /// <summary>按对象、操作人、动作与时间查询，不把受保护的配置发送给审计列表。</summary>
    /// <param name="filter">筛选条件。</param><param name="ct">取消令牌。</param><returns>最近的管理记录。</returns>
    Task<ManagementEntry[]> ReadManagementAsync(ManagementFilter filter, CancellationToken ct);
}

/// <summary>配置版本按记录 ID 读取，审计检索最多返回一百项。</summary>
public sealed record ManagementFilter(Guid? Target = null, string? Actor = null, string? Action = null,
    DateTimeOffset? FromUtc = null, DateTimeOffset? ToUtc = null, Guid? EntryId = null, bool Revisions = false, string? ReasonContains = null, bool? Acknowledged = null)
{
    // 只向更早的版本翻页，避免新提交导致跨页重复。
    public long? BeforeVersion { get; init; }
}
