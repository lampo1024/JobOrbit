namespace JobOrbit;

/// <summary>在 SchedulerEngine 取得存储所有权后初始化宿主声明的任务，复用常规验证和版本记录。</summary>
public sealed partial class SchedulerEngine
{
    // 在启动工作线程之前先验证整个批次，避免后续配置错误时已经写入部分任务。
    private async Task InitializeStartupJobsAsync()
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // 只读取本次首装已确认的示例。宿主声明和回收站记录均优先，示例不得覆盖业务任务。
        var pending = _registry.StartupJobs.Keys.Where(key => !_jobKeys.ContainsKey(key)).ToHashSet(StringComparer.Ordinal);
        foreach (var key in _registry.StartupJobs.Keys.Where(_jobKeys.ContainsKey))
            WorkLog.Write("计划", $"保留已有任务 {key}，状态 {_jobs[_jobKeys[key]].Status}，不覆盖配置");
        WorkLog.Write("计划", $"启动声明 {_registry.StartupJobs.Count} 条，保留已有 {_registry.StartupJobs.Count - pending.Count} 条，待创建 {pending.Count} 条");
        Dictionary<string, InitializationSample>? additions = null;
        if (Initialization?.Samples is { Count: > 0 } samples)
        {
            additions = new(StringComparer.Ordinal);
            foreach (var sample in samples)
            {
                var key = sample.Definition.Key;
                if (!_jobKeys.ContainsKey(key) && pending.Add(key)) additions.Add(key, sample);
            }
            var message = $"示例任务已选 {samples.Count} 个，待创建 {additions.Count} 个，保留已有 {samples.Count - additions.Count} 个";
            WorkLog.Write("计划", message);
            Initialization.Report(88, message);
        }
        if (pending.Count == 0) return;
        var graph = DependencyGraph();
        var now = Now;
        var jobs = new List<JobRecord>();
        var rules = new List<TriggerRecord>();
        foreach (var key in pending)
        {
            // _jobKeys 包含回收站记录。已有任务不重建、不改名，也不补回被管理员删除的规则。
            var (definition, trigger) = additions != null && additions.TryGetValue(key, out var example)
                ? (example.Definition, example.Trigger) : _registry.StartupJobs[key];
            try
            {
                ValidateJob(definition);
                var job = new JobRecord(Guid.NewGuid(), 1, definition, JobStatus.Active, now, now);
                jobs.Add(job);
                if (trigger == null) continue;
                var validated = _calculator.Validate(trigger);
                CheckDependencySource(key, validated, pending, graph);
                var rule = new TriggerRecord(Guid.NewGuid(), job.Id, 1, validated, TriggerStatus.Active, null);
                rules.Add(rule with { NextAtUtc = _calculator.First(rule, now) });
            }
            catch (SchedulerValidationException ex)
            {
                WorkLog.Write("计划", $"启动任务 {key} 校验失败，本批次未提交", started, Microsoft.Extensions.Logging.LogLevel.Error);
                throw new SchedulerValidationException($"启动任务 {key} 配置无效，{ex.Message}");
            }
        }
        await CommitAsync(new(Jobs: jobs, Triggers: rules));
        if (additions is { Count: > 0 }) Initialization?.Report(90, $"已创建 {additions.Count} 个示例任务");
        WorkLog.Write("计划", $"已提交 {jobs.Count} 个新任务、{rules.Count} 个触发器", started);
    }
}
