namespace JobOrbit;

/// <summary>发件箱和延迟计划共享的业务引用。仅使用不含个人信息的业务标识。</summary>
public sealed record BusinessReference(string Kind, string Key);

/// <summary>按版本变更一笔预约。空的新期限代表撤销，重投时保留相同的命令标识。</summary>
public sealed record ReservationCommand(Guid CommandId, long Version, DateTimeOffset? DueAtUtc, string Reason);

/// <summary>随执行记录同事务提交的不可变变更凭据，同时供重复命令确认原结果。</summary>
public sealed record ReservationReceipt(Guid CommandId, long Version, DateTimeOffset OldDueAtUtc,
    DateTimeOffset? DueAtUtc, string Reason, string Actor, DateTimeOffset ChangedAtUtc);
