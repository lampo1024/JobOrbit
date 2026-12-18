using System.Collections.Immutable;

namespace JobOrbit;

/// <summary>首次受理时冻结订阅关系。状态 Accepted 仅表示已生成执行，最终业务结果由执行 ID 查询。</summary>
public sealed record EventTarget(Guid TriggerId, long Generation, Guid JobId, string Group,
    string State = "Pending", Guid? ExecutionId = null, string? Reason = null);

/// <summary>投递回执仅包含状态、不可逆摘要和目标，调用方看不到待投的参数密文。</summary>
public sealed record EventDelivery(Guid Id, string EventKey, string Digest, DateTimeOffset CreatedAtUtc,
    ImmutableArray<EventTarget> Targets, int Attempts, DateTimeOffset? NextAttemptUtc);

/// <summary>内部存储模型，将事件快照与执行提交放在同一事务，避免断电后重复投递。</summary>
internal sealed record EventEnvelope(EventDelivery Receipt, long Version, string? ProtectedPayload)
{
    /// <summary>只有所有目标都已受理才记录，异常或等待中的回执不进入清理索引。</summary>
    public DateTimeOffset? SettledAtUtc { get; init; }
}
