using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace JobOrbit;

/// <summary>流程实例属于调度器单写者。节点只通过已有任务队列执行，不占用等待汇合的 Worker。</summary>
public sealed partial class SchedulerEngine
{
    private readonly Dictionary<Guid, WorkflowRecord> _flows = new();
    private readonly Queue<Guid> _recentFlows = new();

    private void ApplyWorkflow(WorkflowRecord row)
    {
        if (row.Status == "Running" && _flows.GetValueOrDefault(row.Id)?.Status == "Paused")
            foreach (var node in row.Definition.Nodes) MarkReady(node.JobId);
        _flows[row.Id] = row;
        if (row.Status is "Succeeded" or "Failed")
        {
            _recentFlows.Enqueue(row.Id);
            while (_recentFlows.Count > 100) _flows.Remove(_recentFlows.Dequeue());
        }
    }

    // 节点只允许依赖已有节点。拓扑排序既检测环，也确保一次推进不会漏掉跳过分支的下游。
    private WorkflowDefinition SortWorkflow(WorkflowDefinition definition)
    {
        if (definition == null || string.IsNullOrWhiteSpace(definition.Name) || definition.Name.Length > 100 ||
            definition.Nodes is not { Length: > 0 and <= 64 } || definition.Parallelism is < 1 or > 32)
            throw new SchedulerValidationException("工作流需包含 1 至 64 个节点，并发上限为 32。");
        var sorted = new List<WorkflowNode>();
        var known = new HashSet<string>();
        foreach (var node in definition.Nodes)
        {
            if (node == null || node.After == null || node.After.Length > 64 || !known.Add(node.Key) ||
                node.When is not ("all" or "any" or "failure" or "default") || node.After.Length == 0 && node.When != "all")
                throw new SchedulerValidationException("请检查节点标识、前置条件及重复节点。");
            TriggerCalculator.ValidateKey(node.Key, "Node");
            var job = RequireTemplate(ExistingJob(node.JobId));
            if (job.Definition.Concurrency == ConcurrencyPolicy.ReplaceRunning)
                throw new SchedulerValidationException("替换并发策略会取消其他实例，不可作为工作流节点。");
            if (node.When == "default" && (node.Field != null || node.Parameter != null || node.Expected != null))
                throw new SchedulerValidationException("默认分支只需指定前置条件节点。");
            if (node.Field != null || node.Parameter != null || node.Expected != null)
            {
                if (node.Source == null || !node.After.Contains(node.Source) || node.When == "any" ||
                    string.IsNullOrWhiteSpace(node.Field) || node.Field.Length > 120 || node.Expected?.Length > 256)
                    throw new SchedulerValidationException("字段来源必须是确定的前置节点。");
                if (node.Parameter != null)
                {
                    TriggerCalculator.ValidateKey(node.Parameter, "Parameter");
                    if (job.Definition.HandlerKey == "http" || ExecutionRedaction.Sensitive(node.Parameter))
                        throw new SchedulerValidationException("不能映射 HTTP 模板或敏感字段。");
                }
            }
        }
        known.Clear();
        while (sorted.Count < definition.Nodes.Length)
        {
            var node = definition.Nodes.FirstOrDefault(n => !known.Contains(n.Key) && n.After.All(known.Contains));
            if (node == null) throw new SchedulerValidationException("存在循环依赖或未知前置节点。");
            sorted.Add(node with { After = node.After.Distinct().ToArray() });
            known.Add(node.Key);
        }
        return definition with { Nodes = sorted.ToArray() };
    }

    /// <summary>为查询与推送创建不包含节点输出的副本。</summary>
    /// <param name="flow">内部流程快照。</param><returns>面板可见的流程。</returns>
    internal static WorkflowRecord PublicFlow(WorkflowRecord flow) => flow with
    {
        Steps = flow.Steps.ToImmutableDictionary(p => p.Key, p => p.Value with { Output = null }),
        Definition = flow.Definition with { Nodes = flow.Definition.Nodes.Select(n => n with { After = [.. n.After] }).ToArray() }
    };

    /// <summary>读取当前定义、活动实例与最近一百个已结束实例，不返回上游数据。</summary>
    /// <param name="ct">取消令牌。</param><returns>最近创建的实例排在前面。</returns>
    public Task<WorkflowRecord[]> WorkflowsAsync(CancellationToken ct = default) =>
        SendAsync<WorkflowRecord[]>(s => ValueTask.FromResult(s._flows.Values.OrderByDescending(f => f.CreatedAtUtc).Select(PublicFlow).ToArray()), ct);

    /// <summary>保存流程模板，已启动的实例保留原拓扑。</summary>
    /// <param name="definition">节点及依赖。</param><param name="id">新建时为空。</param>
    /// <param name="version">待编辑版本。</param><param name="ct">取消令牌。</param><returns>新版本定义。</returns>
    public Task<WorkflowRecord> SaveWorkflowAsync(WorkflowDefinition definition, Guid? id = null, long version = 0, CancellationToken ct = default) =>
        SendAsync<WorkflowRecord>(async s =>
        {
            if (s._store is not IWorkflowStore) throw new SchedulerValidationException("存储不支持工作流。");
            var d = s.SortWorkflow(definition);
            var old = id.HasValue ? s._flows.GetValueOrDefault(id.Value) : null;
            if (id != null && (old == null || old.DefinitionId != null || old.Version != version)) throw new SchedulerValidationException("模板版本已变化。");
            long next = (old?.Version ?? 0) + 1;
            var row = new WorkflowRecord(id ?? Guid.NewGuid(), next, null, next, d, old?.Status ?? "Enabled", s.Now, ImmutableDictionary<string, WorkflowStep>.Empty);
            await s.CommitAsync(new(Workflow: row));
            return PublicFlow(row);
        }, ct);

    /// <summary>启动、重试、暂停或继续流程，批次标识作为实例主键保证幂等。</summary>
    /// <param name="id">定义或实例。</param><param name="action">操作名称。</param>
    /// <param name="requestId">新实例标识。</param><param name="ct">取消令牌。</param><returns>当前实例或模板。</returns>
    public Task<WorkflowRecord> ControlWorkflowAsync(Guid id, string action, Guid requestId, CancellationToken ct = default) =>
        SendAsync<WorkflowRecord>(async s =>
        {
            if (s._store is not IWorkflowStore store) throw new SchedulerValidationException("存储不支持工作流。");
            var source = s._flows.GetValueOrDefault(id) ?? await store.FindWorkflowAsync(id, s._stop)
                ?? throw new SchedulerValidationException("流程不存在。");
            var created = new List<ExecutionRecord>();
            WorkflowRecord row;
            if (action is "start" or "retry")
            {
                if (requestId == Guid.Empty) throw new SchedulerValidationException("流程实例标识不能为空。");
                if (await store.FindWorkflowAsync(requestId, s._stop) is { } previous)
                {
                    if (previous.DefinitionId != (source.DefinitionId ?? source.Id) || previous.RetryOf != (action == "retry" ? source.Id : null))
                        throw new SchedulerValidationException("实例标识已占用。");
                    return PublicFlow(previous);
                }
                if (action == "start" && source.Status != "Enabled" || action == "retry" && source.Status != "Failed")
                    throw new SchedulerValidationException("仅启用模板可启动，只有已失败实例可重试。");
                var d = s.SortWorkflow(source.Definition);
                var steps = d.Nodes.ToImmutableDictionary(n => n.Key, n => new WorkflowStep("Waiting"));
                row = new(requestId, 1, source.DefinitionId ?? id, source.DefinitionVersion, d, "Running", s.Now, steps, action == "retry" ? source.Id : null);
            }
            else
            {
                var state = (source.Status, action) switch
                {
                    ("Enabled", "disable") => "Disabled",
                    ("Disabled", "enable") => "Enabled",
                    ("Running", "pause") => "Paused",
                    ("Paused", "resume") => "Running",
                    _ => throw new SchedulerValidationException("流程状态不允许该操作。")
                };
                row = source with { Version = source.Version + 1, Status = state };
            }
            if (row.Status == "Running") row = s.PumpWorkflow(row, created);
            await s.CommitAsync(new(Executions: created, Workflow: row));
            return PublicFlow(row);
        }, ct);

    private WorkflowRecord? AdvanceWorkflow(ExecutionRecord parent, List<ExecutionRecord> created)
    {
        if (!parent.IsTerminal || parent.WorkflowId is not { } id || parent.NodeKey is not { } key ||
            !_flows.TryGetValue(id, out var flow) || flow.Steps[key].ExecutionId != parent.Id) return null;
        var result = parent.Attempts.LastOrDefault()?.Report;
        // 仅缓存映射需要的、已脱敏且未截断的 JSON 输出，不向面板重复下发。
        var output = flow.Definition.Nodes.Any(n => n.Source == key) && result is { ResultFormat: "json", ResultTruncated: false } ? result.Result : null;
        var step = new WorkflowStep(parent.Status == ExecutionStatus.Succeeded ? "Succeeded" : "Failed", parent.Id,
            parent.Status == ExecutionStatus.Succeeded ? null : parent.Status.ToString(), output);
        var next = flow with { Version = flow.Version + 1, Steps = flow.Steps.SetItem(key, step) };
        return next.Status == "Paused" ? next : PumpWorkflow(next, created);
    }

    private WorkflowRecord PumpWorkflow(WorkflowRecord flow, List<ExecutionRecord> created)
    {
        var steps = flow.Steps.ToBuilder();
        foreach (var node in flow.Definition.Nodes)
        {
            if (steps[node.Key].State != "Waiting") continue;
            if (steps.Values.Count(n => n.State == "Running") >= flow.Definition.Parallelism) break;
            var parents = node.After.Select(k => steps[k].State).ToArray();
            var done = parents.All(p => p is "Succeeded" or "Failed" or "Skipped");
            var matched = node.When switch
            {
                // 默认分支只接收前置判断全部不匹配的情况，失败不会被当成条件不匹配。
                "default" => node.After.All(k => steps[k].State == "Skipped" && steps[k].Error == "字段条件不匹配"),
                "any" => parents.Contains("Succeeded"),
                "failure" => done && parents.Contains("Failed"),
                _ => parents.All(p => p == "Succeeded")
            };
            if (!matched)
            {
                if (done) steps[node.Key] = new("Skipped", Error: "前置条件未满足");
                continue;
            }
            try
            {
                var job = _jobs[node.JobId];
                if (job.Status != JobStatus.Active || job.Definition.Concurrency == ConcurrencyPolicy.ReplaceRunning)
                    throw new SchedulerValidationException("节点任务已停用或策略不兼容。");
                if (node.Field != null)
                {
                    var source = steps[node.Source!].Output ?? throw new SchedulerValidationException("上游缺少可用 JSON 结果。");
                    using var json = JsonDocument.Parse(source);
                    var value = json.RootElement;
                    foreach (var part in node.Field.Split('.'))
                        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
                            throw new SchedulerValidationException("上游缺少指定字段。");
                    if (value.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Null || node.Field.Split('.').Any(ExecutionRedaction.Sensitive) || value.ToString() == "***") throw new SchedulerValidationException("禁止传递敏感值。");
                    if (node.Expected != null && value.ToString() != node.Expected) { steps[node.Key] = new("Skipped", Error: "字段条件不匹配"); continue; }
                    if (node.Parameter != null)
                    {
                        if (job.Definition.HandlerKey == "http") throw new SchedulerValidationException("不能覆盖 HTTP 配置。");
                        var args = JsonNode.Parse(job.Definition.PayloadJson ?? "{}") as JsonObject ?? throw new SchedulerValidationException("目标参数必须为 JSON 对象。");
                        if (args[node.Parameter] is { } current && current.GetValueKind() != value.ValueKind &&
                            !(current.GetValueKind() is JsonValueKind.True or JsonValueKind.False && value.ValueKind is JsonValueKind.True or JsonValueKind.False))
                            throw new SchedulerValidationException("上游字段与已有参数类型不一致。");
                        args[node.Parameter] = JsonNode.Parse(value.GetRawText());
                        job = job with { Definition = job.Definition with { PayloadJson = args.ToJsonString() } };
                    }
                }
                ValidateJob(job.Definition);
                // 父节点本次提交即释放占用，队列上限为 1 时也应允许串行启动后继。
                var waiting = created.Count(e => e.Version == 1 && !e.IsTerminal) - created.Count(e => e.IsTerminal && _active.ContainsKey(e.Id));
                var accepted = created.Count(e => e.JobId == job.Id && !e.IsTerminal) - created.Count(e => e.JobId == job.Id && e.IsTerminal && _active.ContainsKey(e.Id));
                if (_options.MemoryKeyLimit > 0 && KeyLimitHit(created.Count(e => e.Version == 1)))
                    throw Refused("memory_keys");
                if (SkipBusy(job, accepted) || IsFull(job, waiting))
                    throw new SchedulerValidationException("任务并发或队列已满。");
                var e = NewExecution(job, null, $"workflow:{flow.Id:N}:{flow.CreatedAtUtc.UtcTicks}:{node.Key}", Now, reserved: waiting)
                    with
                { WorkflowId = flow.Id, NodeKey = node.Key };
                created.Add(e);
                steps[node.Key] = new("Running", e.Id);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { steps[node.Key] = new("Failed", Error: "无法映射上下游 JSON 参数。"); }
            catch (SchedulerValidationException ex) { steps[node.Key] = new("Failed", Error: ex.Message); }
        }
        var status = steps.Values.Any(n => n.State is "Waiting" or "Running") ? "Running" :
            steps.Values.Any(n => n.State == "Failed") ? "Failed" : "Succeeded";
        return flow with { Steps = steps.ToImmutable(), Status = status,
            CompletedAtUtc = status is "Succeeded" or "Failed" ? Now : null };
    }
}
