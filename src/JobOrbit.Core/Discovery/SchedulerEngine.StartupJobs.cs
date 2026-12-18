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
    /// <returns>有权查看的示例及可补建触发器的目标 ID，状态为空表示可新建任务。</returns>
    internal Task<Dictionary<string, (JobStatus? Status, Guid? TriggerTarget)>> SampleStatesAsync(InitializationSample[] catalog, CancellationToken ct) =>
        SendAsync<Dictionary<string, (JobStatus?, Guid?)>>(s =>
        {
            var states = new Dictionary<string, (JobStatus?, Guid?)>(StringComparer.Ordinal);
            foreach (var sample in catalog)
            {
                var d = sample.Definition;
                if (SchedulerAccess.Current?.Contains(d.Group) == false) continue;
                if (!s._jobKeys.TryGetValue(d.Key, out var id)) states[d.Key] = (null, null);
                else if (Visible(s._jobs[id]))
                {
                    var job = s._jobs[id];
                    states[d.Key] = (job.Status, s.CanAttachSampleTrigger(sample, job) ? id : null);
                }
            }
            return ValueTask.FromResult(states);
        }, ct);

    // 旧版示例可能只有任务。索引保留已删除的规则，避免把管理员主动删除、暂停或已跑完的规则重新启用。
    private bool CanAttachSampleTrigger(InitializationSample sample, JobRecord job)
    {
        if (sample.Trigger == null || job.Status != JobStatus.Active || _triggersByJob.ContainsKey(job.Id)) return false;
        // MySQL 反序列化后标签集合的引用会变化，仍需逐项核对，禁止给同名的业务任务套用示例规则。
        var definition = job.Definition;
        return definition.Tags.SequenceEqual(sample.Definition.Tags) &&
            (definition with { Tags = sample.Definition.Tags }) == sample.Definition;
    }

    /// <summary>单写者内复核选项。补建请求只允许绑定到打开目录时的原任务，不因并发删除而重建。</summary>
    /// <param name="samples">从宿主目录解析出的示例，客户端无法传入任务定义。</param>
    /// <param name="triggerTargets">管理员明确勾选补建的示例标识及原任务 ID。</param>
    /// <param name="ct">提交前的取消信号。</param>
    /// <returns>实际新建的任务标识、触发器总数及其中补建的数量。</returns>
    internal Task<(string[] Added, int Triggers, int Repaired)> AddSamplesAsync(InitializationSample[] samples,
        IReadOnlyDictionary<string, Guid>? triggerTargets, CancellationToken ct) =>
        SendAsync<(string[], int, int)>(async s =>
        {
            var additions = new Dictionary<string, InitializationSample>(StringComparer.Ordinal);
            var targets = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var sample in samples)
            {
                CheckGroup(sample.Definition.Group);
                var key = sample.Definition.Key;
                if (s._jobKeys.TryGetValue(key, out var id))
                {
                    var job = s._jobs[id];
                    CheckGroup(job.Definition.Group);
                    if (triggerTargets?.GetValueOrDefault(key) != id || !s.CanAttachSampleTrigger(sample, job)) continue;
                    targets.Add(key, id);
                }
                else if (triggerTargets?.ContainsKey(key) == true) continue;
                additions.TryAdd(key, sample);
            }
            if (additions.Count == 0) return ([], 0, 0);
            var count = await s.CommitNewJobsAsync(additions.Keys.ToHashSet(StringComparer.Ordinal), additions, targets);
            return (additions.Keys.Where(key => !targets.ContainsKey(key)).ToArray(), count, targets.Count);
        }, ct);

    // 启动和运行时共用同一套校验与事务。普通示例不依赖其他任务，无需扫描全部触发器构建依赖图。
    private async Task<int> CommitNewJobsAsync(HashSet<string> pending, Dictionary<string, InitializationSample>? additions,
        Dictionary<string, Guid>? triggerTargets = null)
    {
        Dictionary<string, List<string>>? graph = null;
        var now = Now;
        var jobs = new List<JobRecord>();
        var rules = new List<TriggerRecord>();
        foreach (var key in pending)
        {
            // 只有管理页明确选择的旧示例可以复用现有 ID，启动时始终跳过已有任务。
            var (definition, trigger) = additions != null && additions.TryGetValue(key, out var example)
                ? (example.Definition, example.Trigger) : _registry.StartupJobs[key];
            try
            {
                if (triggerTargets == null || !triggerTargets.TryGetValue(key, out var jobId))
                {
                    ValidateJob(definition);
                    jobId = Guid.NewGuid();
                    jobs.Add(new(jobId, 1, definition, JobStatus.Active, now, now));
                }
                if (trigger == null) continue;
                var validated = _calculator.Validate(trigger);
                if (validated.Kind == TriggerKind.AfterSuccess)
                    CheckDependencySource(key, validated, pending, graph ??= DependencyGraph());
                var rule = new TriggerRecord(Guid.NewGuid(), jobId, 1, validated, TriggerStatus.Active, null);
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
