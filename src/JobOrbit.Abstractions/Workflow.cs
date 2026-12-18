using System.Collections.Immutable;

namespace JobOrbit;

/// <summary>节点由任务和前置节点构成，条件与参数映射只读取上游脱敏 JSON 字段。</summary>
public sealed record WorkflowNode(string Key, Guid JobId, string[] After, string When = "all",
    string? Source = null, string? Field = null, string? Expected = null, string? Parameter = null);

/// <summary>一次流程运行固定使用启动时的定义，不受之后编辑影响。</summary>
public sealed record WorkflowDefinition(string Name, WorkflowNode[] Nodes, int Parallelism = 4);
/// <summary>节点状态由所属执行的最终结果推进，自动重试不会触发下游。</summary>
public sealed record WorkflowStep(string State, Guid? ExecutionId = null, string? Error = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Output = null);
/// <summary>无定义引用时为流程模板，否则为实例。版本及节点推进与执行记录在同一事务内提交。</summary>
public sealed record WorkflowRecord(Guid Id, long Version, Guid? DefinitionId, long DefinitionVersion, WorkflowDefinition Definition,
    string Status, DateTimeOffset CreatedAtUtc, ImmutableDictionary<string, WorkflowStep> Steps, Guid? RetryOf = null)
{
    /// <summary>历史实例可能缺少此字段，缺少时不推断完成时间，避免误删。</summary>
    public DateTimeOffset? CompletedAtUtc { get; init; }
}
/// <summary>扩展存储按主键定位已结束实例，重投时可复用同一条记录。</summary>
public interface IWorkflowStore
{
    /// <summary>从持久化存储定位一次流程。</summary>
    /// <param name="id">模板或实例标识。</param><param name="ct">取消令牌。</param><returns>未找到时为空。</returns>
    Task<WorkflowRecord?> FindWorkflowAsync(Guid id, CancellationToken ct);
}
