namespace JobOrbit;

/// <summary>用隔离的 TriggerCalculator 还原时间计划，检查部署和规则间的冲突。绝不调用自定义业务代码。</summary>
internal static class InspectionPlanner
{
    // 限制时间计算次数以及返回的偏移量数量。按全局时间顺序推进，避免单个高频任务独占前半段。
    private const int MaxSteps = 100_000;

    /// <summary>同一任务的多个触发器共享这个累加器，记录精确时间冲突及每秒负载。</summary>
    private sealed class Result(JobRecord job, TriggerRecord[] rules)
    {
        internal readonly List<int> Seconds = [];
        internal readonly Dictionary<string, InspectionFinding> Findings = [];
        internal DateTimeOffset? Previous;
        internal int Conflicts;
        internal DateTimeOffset? LastConflict;

        /// <summary>同类风险每个任务只展示一次，避免大量失效规则淹没其他建议。</summary>
        /// <param name="code">稳定的风险标识。</param><param name="level">严重程度。</param>
        /// <param name="title">简短结论。</param><param name="advice">可执行的排查建议。</param>
        internal void Add(string code, string level, string title, string advice) =>
            Findings.TryAdd(code, new(code, level, title, advice));

        /// <summary>只返回展示字段，不携带处理器参数、请求快照或自定义配置。</summary>
        /// <returns>可直接用于管理端和导出的单个任务结果。</returns>
        internal InspectedJob Export()
        {
            if (Conflicts > 0)
                Add("collision", "warning", $"{Conflicts} 个时刻重复触发", "检查同一任务的多条规则，调整其中一条的时间或停用重复规则。");
            return new(job.Id, job.Version, job.Definition.Key, job.Definition.Name ?? job.Definition.Key,
                job.Definition.Group, rules.Select(t => new InspectedRule(t.Id, t.Version, t.Generation,
                    t.Status == TriggerStatus.Paused)).ToArray(), [.. Seconds], [.. Findings.Values]);
        }
    }

    /// <summary>检查可见任务并生成固定时间窗口的负载样本。</summary>
    /// <param name="now">调度器时钟。</param><param name="dispatchEnabled">是否允许派发。</param>
    /// <param name="jobs">可见且未删除的任务，暂停任务只用于依赖判断。</param>
    /// <param name="rules">启用任务关联的未删除规则。</param><param name="registry">该宿主的处理器注册表。</param>
    /// <param name="hasCustom">只核对扩展是否存在，不执行业务规则。</param>
    /// <param name="scoped">分组身份不能探测不可见的上游。</param><param name="ct">中止信号。</param>
    /// <returns>本轮巡检报告。</returns>
    internal static ScheduleInspection Build(DateTimeOffset now, bool dispatchEnabled, JobRecord[] jobs,
        TriggerRecord[] rules, JobRegistry registry, Func<string, bool> hasCustom, bool scoped, CancellationToken ct)
    {
        var from = DateTimeOffset.FromUnixTimeSeconds((now.ToUnixTimeSeconds() / 60 + 1) * 60);
        var to = from.AddHours(1);
        var byKey = jobs.ToDictionary(j => j.Definition.Key, StringComparer.Ordinal);
        var grouped = rules.ToLookup(t => t.JobId);
        var calculator = new TriggerCalculator([]);
        var queue = new PriorityQueue<(TriggerRecord Rule, Result Row, int Remaining), DateTimeOffset>();
        var rows = new List<Result>();
        var conditional = 0;
        foreach (var job in jobs.Where(j => j.Status == JobStatus.Active).OrderBy(j => j.Definition.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var related = grouped[job.Id].ToArray();
            var row = new Result(job, related);
            rows.Add(row);
            if (!registry.Contains(job.Definition.HandlerKey))
                row.Add("handler", "error", "处理器未注册", "核对部署的程序集、扫描范围与处理器标识，恢复注册后再执行。");
            if (related.Length == 0)
                row.Add("manual", "info", "未配置触发器", "仅手动或由工作流启动时可忽略。如需自动执行，请添加触发器。");
            else if (related.All(t => t.Status == TriggerStatus.Paused))
                row.Add("suspended", "info", "全部规则已暂停", "检查恢复时间，确认是否仍需暂停。");

            foreach (var t in related.Where(t => t.Status == TriggerStatus.Active))
            {
                var d = t.Definition;
                var remaining = d.MaxFires == 0 ? int.MaxValue : d.MaxFires - t.Fired;
                if (remaining <= 0 || d.EndAtUtc <= now)
                {
                    row.Add("expired", "warning", "规则已到期或次数用尽", "检查截止时间和触发次数。如需继续运行，请更新规则。");
                    continue;
                }
                if (d.EndAtUtc <= now.AddDays(1))
                    row.Add("expiring", "info", "规则将在 24 小时内到期", "确认截止时间是否符合预期，必要时提前延长。");
                if (d.Kind is TriggerKind.AfterSuccess or TriggerKind.Event)
                {
                    conditional++;
                    if (d.Kind == TriggerKind.AfterSuccess)
                    {
                        // 受限身份无法区分已删除和其他分组的任务，不能暴露上游标识或状态。
                        var source = byKey.GetValueOrDefault(d.EventKey!);
                        if (source?.Status == JobStatus.Paused || (source == null && !scoped))
                            row.Add("dependency", "error", "成功依赖的上游不可用", "检查上游是否已暂停或移入回收站，或重新选择依赖任务。");
                    }
                    continue;
                }
                if (d.Kind == TriggerKind.Custom && !hasCustom(d.CustomKey!))
                {
                    row.Add("custom", "error", "自定义规则未注册", "核对自定义触发器所在程序集与规则标识。");
                    continue;
                }
                // 这两类规则只接受引擎已算出的下一次，固定延迟等待完成时 NextAtUtc 为空属正常。
                if (d.Kind is TriggerKind.Custom or TriggerKind.FixedDelay) conditional++;
                if (t.NextAtUtc is not { } next)
                {
                    if (t.WaitingExecutionId == null && d.Kind != TriggerKind.Once)
                        row.Add("idle", "warning", "规则没有后续时间", "核对执行周期、工作日和允许执行时段。");
                    continue;
                }
                if (next < to) queue.Enqueue((t, row, remaining), next);
            }
        }

        var steps = 0;
        while (steps < MaxSteps && queue.TryDequeue(out var cursor, out var at))
        {
            ct.ThrowIfCancellationRequested();
            steps++;
            var (rule, row, remaining) = cursor;
            if (at >= from)
            {
                // 同秒不一定同一瞬间。碰撞判定保留精度，仅图表与错峰试算使用秒桶。
                if (at == row.Previous && at != row.LastConflict)
                {
                    row.Conflicts++;
                    row.LastConflict = at;
                }
                row.Previous = at;
                row.Seconds.Add((int)((at - from).Ticks / TimeSpan.TicksPerSecond));
            }
            if (remaining == 1 || rule.Definition.Kind is not (TriggerKind.Cron or TriggerKind.FixedRate)) continue;
            try
            {
                if (calculator.Next(rule, at) is { } next && next < to)
                    queue.Enqueue((rule, row, remaining - 1), next);
            }
            catch (SchedulerValidationException)
            {
                row.Add("invalid", "error", "无法计算后续计划", "请检查部署环境支持的时区、Cron 表达式和日期限制。");
            }
        }
        return new(now, from, to, dispatchEnabled, conditional, queue.Count > 0, rows.Select(r => r.Export()).ToArray());
    }
}
