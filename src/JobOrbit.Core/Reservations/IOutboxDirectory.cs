namespace JobOrbit;

/// <summary>业务发件箱交给管理面板的有限回执，只携带定位信息，不返回参数和连接配置。</summary>
public sealed record DeliveryReceipt(Guid RequestId, BusinessReference Business, DateTimeOffset DueAtUtc,
    Guid? ExecutionId, string State, int Attempts, string? Issue, DateTimeOffset? NextCheckUtc);

/// <summary>发件箱可选管理入口。宿主显式暴露的任务才可由管理 API 对账。</summary>
public interface IOutboxDirectory
{
    /// <summary>投递目标的唯一任务标识。</summary>
    string JobKey { get; }

    /// <summary>读取某个业务标识的回执，省略标识时列出待人工核对的投递。</summary>
    /// <param name="businessKey">非敏感业务号。</param><param name="ct">查询期限。</param><returns>至多一百条回执。</returns>
    Task<IReadOnlyList<DeliveryReceipt>> FindAsync(string? businessKey, CancellationToken ct = default);

    /// <summary>只将待人工核对的记录交回发件箱，不重放已受理的执行。</summary>
    /// <param name="id">原请求标识。</param><param name="ct">请求期限。</param><returns>是否成功变更。</returns>
    Task<bool> RetryAsync(Guid id, CancellationToken ct = default);
}
