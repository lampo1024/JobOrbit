namespace JobOrbit;

/// <summary>管理审计和配置历史共用的追加记录。配置快照在引擎侧保护，禁止管理 API 直接序列化密文。</summary>
public sealed record ManagementEntry(Guid Id, DateTimeOffset AtUtc, string Actor, string Action, Guid? Target,
    bool Success, string? Reason = null, long? Version = null, [property: System.Text.Json.Serialization.JsonIgnore] string? ProtectedConfig = null, bool Acknowledged = false)
{
    /// <summary>仅运维日志携带结构化摘要，普通管理审计和配置版本不占用此表。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public OperationDetails? Operation { get; init; }

    /// <summary>仅用户请求带有客户端摘要。旧记录及调度器自主事件保留空值。</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AuditClient? Client { get; init; }
}

/// <summary>管理请求的来源摘要，随 ManagementEntry 存储和推送，不携带任何原始请求头。</summary>
/// <param name="Ip">宿主解析的连接地址。无法获取时为空。</param>
/// <param name="Browser">由客户端声明识别的浏览器及主版本，或客户端类型。</param>
/// <param name="OperatingSystem">由客户端声明识别的系统名称。</param>
/// <param name="Device">设备类别，不含唯一标识。</param>
public sealed record AuditClient(string? Ip, string Browser, string OperatingSystem, string Device);

/// <summary>一项维护影响的逻辑表。计数按提交的业务记录计算，关联索引不重复计数。</summary>
/// <param name="Source">来源表或内存集合。</param><param name="Destination">归档目标，清理时为空。</param>
/// <param name="Category">数据分类。</param><param name="Days">保留天数。</param>
/// <param name="Rows">开始时未知，结算时为本轮已提交的数量。</param>
public sealed record OperationEffect(string Source, string? Destination, HistoryCategory Category, int Days, long? Rows);

/// <summary>由维护服务生成的开始或结算事件，与管理审计共享筛选和实时推送协议。</summary>
/// <param name="Stage">当前阶段或结束原因。</param><param name="Automatic">后台自动执行标志。</param>
/// <param name="StartedAtUtc">本轮开始时间。</param><param name="ElapsedMs">结算时的单调时钟耗时。</param>
/// <param name="Batches">已提交且发生变更的批次数。</param><param name="Tables">按分类列出的表级影响。</param>
public sealed record OperationDetails(string Stage, bool Automatic, DateTimeOffset StartedAtUtc, long? ElapsedMs,
    int Batches, IReadOnlyList<OperationEffect> Tables);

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
    /// <summary>只查独立运维日志，避免维护页读取无关的告警或配置变更。</summary>
    public bool OperationsOnly { get; init; }
    // 只向更早的版本翻页，避免新提交导致跨页重复。
    public long? BeforeVersion { get; init; }
}
