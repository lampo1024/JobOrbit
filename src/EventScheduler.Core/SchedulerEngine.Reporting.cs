namespace EventScheduler;

/// <summary>批量执行的目标可以是任务或原失败执行，调用方在重投时复用同一个请求标识。</summary>
public sealed record BatchRun(Guid RequestId, Guid[] Ids, bool ReplayFailures = false);
/// <summary>逐项返回执行标识或业务拒绝原因，允许安全重投传输中断的批次。</summary>
public sealed record BatchRunItem(Guid Id, Guid? ExecutionId, string? Error);

/// <summary>面板共用查询与批量提交入口，不在调度循环内做历史聚合。</summary>
public sealed partial class SchedulerEngine
{
    /// <summary>返回含已删除规则的索引，历史详情仍能定位旧规则。</summary>
    /// <param name="ct">取消令牌。</param><returns>当前规则列表。</returns>
    public Task<TriggerRecord[]> RuleIndexAsync(CancellationToken ct = default) =>
        SendAsync<TriggerRecord[]>(s => ValueTask.FromResult(s._triggers.Values.Where(t => Visible(s._jobs[t.JobId])).ToArray()), ct);

    /// <summary>按指定创建时间窗口统计执行结果，缺省为最近七天。</summary>
    /// <param name="fromUtc">包含下界。</param><param name="toUtc">排除上界。</param>
    /// <param name="ct">取消令牌。</param><returns>任务统计，分母包括所有终态。</returns>
    public async Task<IReadOnlyList<JobStatistics>> StatisticsAsync(DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken ct = default)
    {
        var end = toUtc ?? Now.AddTicks(1);
        if (end.Year < 2) throw new SchedulerValidationException("无效的统计时间。");
        var start = fromUtc ?? end.AddDays(-7);
        if (start >= end) throw new SchedulerValidationException("统计起点必须早于终点。");
        if (_store is not IJobStatisticsStore store) throw new SchedulerValidationException("当前存储未实现任务统计。");
        var data = await store.StatisticsAsync(start, end, ct);
        if (SchedulerAccess.Current is not { Global: false }) return data;
        var allowed = (await ListJobsAsync(ct)).Select(j => j.Id).ToHashSet();
        return data.Where(r => allowed.Contains(r.JobId)).ToArray();
    }

    /// <summary>批量执行或重放失败记录。逐一提交让其他调度命令有机会插入，基础设施异常交由调用方重投。</summary>
    /// <param name="batch">批次标识和最多一百个目标。</param><param name="ct">取消后停止受理剩余目标。</param>
    /// <returns>每个不同目标的执行结果。</returns>
    public async Task<BatchRunItem[]> RunBatchAsync(BatchRun batch, CancellationToken ct = default)
    {
        if (batch.RequestId == Guid.Empty || batch.Ids is not { Length: > 0 and <= 100 })
            throw new SchedulerValidationException("批量执行需提供请求标识和 1 至 100 个目标。");
        var results = new List<BatchRunItem>();
        foreach (var id in batch.Ids.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var jobId = id;
                if (batch.ReplayFailures)
                {
                    var row = await GetExecutionAsync(id, ct);
                    if (row?.Status is not (ExecutionStatus.Failed or ExecutionStatus.DeadLetter))
                        throw new SchedulerValidationException("仅能批量重试失败或已终止的执行。");
                    jobId = row.JobId;
                }
                var plan = new RunPlan(batch.RequestId, ReplayId: batch.ReplayFailures ? id : null);
                results.Add(new(id, (await RunPlanAsync(jobId, plan, ct)).Single(), null));
            }
            catch (SchedulerValidationException ex) { results.Add(new(id, null, ex.Message)); }
        }
        return results.ToArray();
    }
}
