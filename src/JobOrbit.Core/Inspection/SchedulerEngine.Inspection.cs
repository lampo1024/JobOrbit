namespace JobOrbit;

/// <summary>巡检中的单个发现。固定代码便于接入方筛选，说明不透传业务参数或底层异常。</summary>
public sealed record InspectionFinding(string Code, string Level, string Title, string Advice);

/// <summary>规则的版本摘要，用于识别报告生成后由面板修改的计划，正常推进游标不改变代次。</summary>
public sealed record InspectedRule(Guid Id, long Version, long Generation, bool Paused);

/// <summary>启用任务的检查结果。Seconds 是相对报告起点的秒偏移，重复值代表同秒多次触发。</summary>
public sealed record InspectedJob(Guid Id, long Version, string Key, string Name, string Group,
    InspectedRule[] Rules, int[] Seconds, InspectionFinding[] Findings);

/// <summary>调度巡检的只读快照。依赖事件或完成时间的规则单独计数，避免将未知负载误报为零。</summary>
public sealed record ScheduleInspection(DateTimeOffset CreatedAtUtc, DateTimeOffset FromUtc, DateTimeOffset ToUtc,
    bool DispatchEnabled, int ConditionalRules, bool Truncated, InspectedJob[] Jobs);

/// <summary>在调度线程提取当前账号可见的不可变快照，交给 InspectionPlanner 独立推演。</summary>
public sealed partial class SchedulerEngine
{
    /// <summary>检查启用任务和接下来六十个完整自然分钟的计划，既不执行任务也不访问历史表。</summary>
    /// <param name="ct">请求中止或宿主关闭时取消推演。</param>
    /// <returns>仅含授权范围内任务的诊断和触发分布。</returns>
    public async Task<ScheduleInspection> InspectScheduleAsync(CancellationToken ct = default)
    {
        var scoped = SchedulerAccess.Current is { Global: false };
        var snapshot = await SendAsync(s =>
        {
            // 和调度器共用同一时点的任务、规则与派发开关，计算时不再读取可变字典。
            var jobs = s._jobs.Values.Where(j => j.Status != JobStatus.Deleted && Visible(j)).ToArray();
            var rules = s._triggers.Values.Where(t => t.Status != TriggerStatus.Deleted &&
                s._jobs[t.JobId].Status == JobStatus.Active && Visible(s._jobs[t.JobId])).ToArray();
            return ValueTask.FromResult((s.Now, s._policy.DispatchEnabled, jobs, rules));
        }, ct);
        var report = InspectionPlanner.Build(snapshot.Now, snapshot.DispatchEnabled, snapshot.jobs, snapshot.rules,
            _registry, _calculator.HasCustomRule, scoped, ct);
        // 计算期间可能有跨组迁移，除端点的账号前后核验，还需复核快照中的任务可见性。
        if (scoped)
            await SendAsync(s =>
            {
                if (snapshot.jobs.Any(job => !s._jobs.TryGetValue(job.Id, out var current) || !Visible(current)))
                    throw new SchedulerAccessDeniedException();
                return ValueTask.FromResult(true);
            }, ct);
        return report;
    }
}
