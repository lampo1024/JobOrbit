using System.Text.Json;
using System.Text.Json.Nodes;

namespace JobOrbit;

/// <summary>仅传输静态配置。依赖通过任务标识重新绑定，不复制执行游标、历史和内部 ID。</summary>
public sealed record JobPackage(int FormatVersion, JobTemplate[] Jobs);

/// <summary>任务及其非删除规则，导入后均保持暂停。</summary>
public sealed record JobTemplate(JobDefinition Definition, TriggerDefinition[] Triggers);

/// <summary>导入预览与提交共用的校验结果，存在任何错误时整批不写入。</summary>
public sealed record ImportResult(int Jobs, int Triggers, string[] Errors, bool Imported);

/// <summary>通过单写者处理任务迁移和回收，校验通过后统一由 StoreChange 提交。</summary>
public sealed partial class SchedulerEngine
{
    private IEnumerable<TriggerRecord> RetainedRules(Guid id) =>
        (_triggersByJob.GetValueOrDefault(id) ?? []).Select(key => _triggers[key]).Where(t => t.Status != TriggerStatus.Deleted);

    /// <summary>从当前可见任务生成不含运行状态的脱敏配置包。</summary>
    /// <param name="ids">勾选的任务标识。</param><param name="ct">取消等待。</param><returns>可供预览导入的配置包。</returns>
    public Task<JobPackage> ExportJobsAsync(Guid[] ids, CancellationToken ct = default) =>
        SendAsync<JobPackage>(s =>
        {
            if (ids is not { Length: > 0 and <= 100 }) throw new SchedulerValidationException("请选择 1 至 100 个任务。");
            var jobs = ids.Distinct().Select(s.ExistingJob).Select(RequireTemplate).Select(j => new JobTemplate(
                j.Definition with { PayloadJson = ExportParameters(j.Definition) },
                s.RetainedRules(j.Id).Select(t => t.Definition with
                {
                    CustomConfigJson = ExecutionRedaction.Parameters(t.Definition.CustomConfigJson)
                }).ToArray())).ToArray();
            return ValueTask.FromResult(new JobPackage(1, jobs));
        }, ct);

    // 任意请求头和文本正文都可能承载非标准凭据。只保留策略、脱敏地址和凭据引用，用目标宿主的密钥解析。
    private static string? ExportParameters(JobDefinition job)
    {
        if (job.PayloadJson == null || job.HandlerKey != "http") return ExecutionRedaction.Parameters(job.PayloadJson);
        try
        {
            var payload = JsonNode.Parse(job.PayloadJson, new JsonNodeOptions { PropertyNameCaseInsensitive = true }) as JsonObject;
            if (payload?["url"] is not JsonValue value || !value.TryGetValue<string>(out var url) ||
                !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0)
                return null;
            payload.Remove("headers");
            payload.Remove("body");
            var address = HttpRequestCapture.Address(uri);
            // Uri 会转义花括号。只还原模板里确实存在且未被掩码的变量，不解码整个地址。
            foreach (var name in new[] { "today", "yesterday", "scheduledTime", "jobId", "executionId", "jobKey" })
                if (url.Contains("${" + name + "}", StringComparison.Ordinal))
                    address = address.Replace("$%7B" + name + "%7D", "${" + name + "}", StringComparison.OrdinalIgnoreCase);
            payload["url"] = address;
            return payload.ToJsonString();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { return null; }
    }

    /// <summary>用一份依赖图验证所有新增规则，正式提交时重新核验标识与授权，不信任预览结果。</summary>
    /// <param name="package">导入配置包。</param><param name="preview">仅检查，不写入。</param>
    /// <param name="ct">取消等待。</param><returns>可定位至任务、规则的校验结果。</returns>
    public Task<ImportResult> ImportJobsAsync(JobPackage package, bool preview = true, CancellationToken ct = default) =>
        SendAsync<ImportResult>(async s =>
        {
            if (package is not { FormatVersion: 1, Jobs.Length: > 0 and <= 100 } ||
                package.Jobs.Sum(x => (long)(x?.Triggers?.Length ?? 0)) > 1000)
                throw new SchedulerValidationException("仅支持版本 1，每批 1 至 100 个任务、最多 1000 条规则。");
            var errors = new List<string>();
            var jobs = new List<JobRecord>();
            var rules = new List<TriggerRecord>();
            var byJob = new Dictionary<Guid, TriggerDefinition[]>();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var now = s.Now;
            foreach (var (item, index) in package.Jobs.Select((item, index) => (item, index)))
            {
                if (item?.Definition is not { } d || item.Triggers == null)
                {
                    errors.Add($"第 {index + 1} 项缺少定义或规则列表。");
                    continue;
                }
                CheckGroup(d.Group);
                if (d.Key != null && (!keys.Add(d.Key) || s._jobKeys.ContainsKey(d.Key)))
                    errors.Add($"{d.Key} · 标识冲突（含回收站或包内重复）。");
                try { s.ValidateJob(d); }
                catch (SchedulerValidationException ex) { errors.Add($"第 {index + 1} 项 {d.Key} · {ex.Message}"); continue; }
                var job = new JobRecord(Guid.NewGuid(), 1, d, JobStatus.Paused, now, now);
                jobs.Add(job);
                byJob.Add(job.Id, item.Triggers);
            }
            var graph = s.DependencyGraph();
            foreach (var job in jobs)
            {
                var key = job.Definition.Key;
                var definitions = byJob[job.Id];
                for (var i = 0; i < definitions.Length; i++)
                {
                    var rule = new TriggerRecord(Guid.NewGuid(), job.Id, 1, definitions[i], TriggerStatus.Paused, null);
                    try
                    {
                        rule = rule with { Definition = s._calculator.Validate(rule.Definition) };
                        s.CheckDependencySource(key, rule.Definition, keys, graph);
                        rules.Add(rule with { NextAtUtc = s._calculator.First(rule, now) });
                    }
                    catch (SchedulerValidationException ex) { errors.Add($"{key} · 规则 {i + 1} · {ex.Message}"); }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException)
                    { errors.Add($"{key} · 规则 {i + 1} · 无法计算首次执行时间。"); }
                    finally { s._calculator.Forget(rule.Id); }
                }
            }
            var commit = !preview && errors.Count == 0;
            if (commit) await s.CommitAsync(new(Jobs: jobs, Triggers: rules));
            return new(package.Jobs.Length, rules.Count, errors.ToArray(), commit);
        }, ct);

    private Dictionary<string, List<string>> DependencyGraph(Guid? replacing = null) =>
        _triggers.Values.Where(t => t.Id != replacing && t.Status != TriggerStatus.Deleted && t.Definition.Kind == TriggerKind.AfterSuccess &&
            _jobs[t.JobId].Status != JobStatus.Deleted).GroupBy(t => t.Definition.EventKey!)
            .ToDictionary(g => g.Key, g => g.Select(t => _jobs[t.JobId].Definition.Key).ToList(), StringComparer.Ordinal);

    // 同一批中允许先声明下游任务。既有依赖仍参与环检测，错误信息不暴露无权访问的任务。
    private void CheckDependencySource(string key, TriggerDefinition rule, HashSet<string> added,
        Dictionary<string, List<string>> graph)
    {
        if (rule.Kind != TriggerKind.AfterSuccess) return;
        var source = rule.EventKey!;
        if (!added.Contains(source) && (!_jobKeys.TryGetValue(source, out var id) ||
            _jobs[id].Status == JobStatus.Deleted || !Visible(_jobs[id])))
            throw new SchedulerValidationException("依赖任务不存在、已删除或不可访问。");
        AddDependencyEdge(graph, source, key);
    }

    // 新增 source → key 前只需检查从 key 能否到达 source，预览与日常编辑共用同一环检测。
    private static void AddDependencyEdge(Dictionary<string, List<string>> graph, string source, string key)
    {
        var seen = new HashSet<string>();
        var stack = new Stack<string>();
        stack.Push(key);
        while (stack.TryPop(out var node))
        {
            if (node == source) throw new SchedulerValidationException("任务依赖形成循环。");
            if (seen.Add(node) && graph.TryGetValue(node, out var children))
                foreach (var child in children) stack.Push(child);
        }
        if (!graph.TryGetValue(source, out var targets)) graph[source] = targets = [];
        targets.Add(key);
    }

    /// <summary>恢复原任务及其规则，保留版本历史和次数上限，清除自动恢复时间以免意外激活。</summary>
    /// <param name="id">回收站任务标识。</param><param name="expectedVersion">删除后的版本。</param>
    /// <param name="ct">取消等待。</param><returns>已暂停的任务。</returns>
    public Task<JobRecord> RecoverJobAsync(Guid id, long expectedVersion, CancellationToken ct = default) =>
        SendAsync<JobRecord>(async s =>
        {
            var job = s.GetJob(id);
            if (job.Status != JobStatus.Deleted || job.Version != expectedVersion)
                throw new SchedulerValidationException("回收站记录已变化，请刷新。");
            s.ValidateJob(job.Definition);
            var graph = s.DependencyGraph();
            var rules = s.RetainedRules(id).Select(t =>
            {
                s._calculator.Validate(t.Definition);
                s.CheckDependencySource(job.Definition.Key, t.Definition, [], graph);
                return t with { Status = TriggerStatus.Paused, ResumeAtUtc = null, Version = t.Version + 1 };
            }).ToArray();
            job = job with { Status = JobStatus.Paused, Version = job.Version + 1, UpdatedAtUtc = s.Now, PauseReason = null };
            await s.CommitAsync(new(Jobs: [job], Triggers: rules));
            return job;
        }, ct);
}
