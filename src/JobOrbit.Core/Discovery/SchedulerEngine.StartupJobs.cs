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
        int count;
        try { count = await CommitNewJobsAsync(pending, additions); }
        catch (SchedulerValidationException ex)
        {
            WorkLog.Write("计划", ex.Message, started, Microsoft.Extensions.Logging.LogLevel.Error);
            throw;
        }
        if (additions is { Count: > 0 }) Initialization?.Report(90, $"已创建 {additions.Count} 个示例任务");
        WorkLog.Write("计划", $"已提交 {pending.Count} 个新任务、{count} 个触发器", started);
    }

    /// <summary>只按示例键读取状态，避免扫描所有任务及泄露已迁到未授权分组的记录。</summary>
    /// <param name="catalog">面板提供的服务端目录。</param><param name="ct">取消信号。</param>
    /// <returns>有权查看的示例，状态为空表示可添加。</returns>
    internal Task<Dictionary<string, JobStatus?>> SampleStatesAsync(InitializationSample[] catalog, CancellationToken ct) =>
        SendAsync<Dictionary<string, JobStatus?>>(s =>
        {
            var states = new Dictionary<string, JobStatus?>(StringComparer.Ordinal);
            foreach (var sample in catalog)
            {
                var d = sample.Definition;
                if (SchedulerAccess.Current?.Contains(d.Group) == false) continue;
                if (!s._jobKeys.TryGetValue(d.Key, out var id)) states[d.Key] = null;
                else if (Visible(s._jobs[id])) states[d.Key] = s._jobs[id].Status;
            }
            return ValueTask.FromResult(states);
        }, ct);

    /// <summary>在调度命令内按任务标识去重，避免两个管理员同时添加时重复创建任务或触发器。</summary>
    /// <param name="samples">从宿主目录解析出的示例，客户端无法传入任务定义。</param>
    /// <param name="ct">提交前的取消信号。</param>
    /// <returns>本次实际创建的任务标识，包含暂停和回收站记录在内的已有任务均跳过。</returns>
    internal Task<string[]> AddSamplesAsync(InitializationSample[] samples, CancellationToken ct) =>
        SendAsync<string[]>(async s =>
        {
            var additions = new Dictionary<string, InitializationSample>(StringComparer.Ordinal);
            foreach (var sample in samples)
            {
                CheckGroup(sample.Definition.Group);
                var key = sample.Definition.Key;
                if (s._jobKeys.TryGetValue(key, out var id)) CheckGroup(s._jobs[id].Definition.Group);
                else additions.TryAdd(key, sample);
            }
            if (additions.Count == 0) return [];
            await s.CommitNewJobsAsync(additions.Keys.ToHashSet(StringComparer.Ordinal), additions);
            return additions.Keys.ToArray();
        }, ct);

    // 启动和运行时共用同一套校验与事务。普通示例不依赖其他任务，无需扫描全部触发器构建依赖图。
    private async Task<int> CommitNewJobsAsync(HashSet<string> pending, Dictionary<string, InitializationSample>? additions)
    {
        Dictionary<string, List<string>>? graph = null;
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
                if (validated.Kind == TriggerKind.AfterSuccess)
                    CheckDependencySource(key, validated, pending, graph ??= DependencyGraph());
                var rule = new TriggerRecord(Guid.NewGuid(), job.Id, 1, validated, TriggerStatus.Active, null);
                rules.Add(rule with { NextAtUtc = _calculator.First(rule, now) });
            }
            catch (Exception ex) when (ex is SchedulerValidationException or ArgumentException or InvalidOperationException or OverflowException)
            {
                foreach (var rule in rules) _calculator.Forget(rule.Id);
                var reason = ex is SchedulerValidationException ? ex.Message : "请检查任务参数和触发规则。";
                throw new SchedulerValidationException($"任务 {key} 配置无效，本批次未提交，{reason}");
            }
        }
        await CommitAsync(new(Jobs: jobs, Triggers: rules));
        return rules.Count;
    }
}
