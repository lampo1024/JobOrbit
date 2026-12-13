namespace EventScheduler;

/// <summary>只计算首次排队。未设置告警阈值的任务单独计数，不能视为正常或超期。</summary>
internal sealed record Backlog(int Waiting, int Overdue, int Unlimited, DateTimeOffset? OldestUtc);

/// <summary>概览和执行明细的统一入口，排队取内存当前状态，两个排行按同一终态时间窗口筛选。</summary>
public sealed partial class SchedulerEngine
{
    // 分组变动后既要检查当前任务，也要检查执行被接受时的快照分组。
    private IEnumerable<(ExecutionRecord Row, int Limit)> Waiting(DateTimeOffset now)
    {
        foreach (var id in _pendingNodes.Keys)
        {
            var row = _active[id];
            var job = _jobs[row.JobId];
            if (row.Attempt != 0 || row.ScheduledAtUtc > now || !Visible(job) ||
                SchedulerAccess.Current?.Contains(row.Snapshot.Group) == false) continue;
            var policy = job.Definition.Alerts;
            yield return (row, policy is { Enabled: false } ? 0 : policy?.DelaySeconds ?? _options.AlertDelaySeconds);
        }
    }

    private static bool Late(ExecutionRecord row, int limit, DateTimeOffset now) =>
        limit > 0 && (now - row.ScheduledAtUtc).TotalSeconds >= limit;

    /// <summary>通过调度邮箱取得积压和采样时间，供首屏和同一连接的后续增量复用。</summary>
    /// <param name="ct">请求取消令牌。</param><returns>当前时刻和可见的积压摘要。</returns>
    internal Task<(DateTimeOffset At, Backlog Queue)> BacklogAsync(CancellationToken ct) =>
        SendAsync<(DateTimeOffset, Backlog)>(s =>
        {
            var now = s.Now;
            int count = 0, late = 0, unlimited = 0;
            DateTimeOffset? oldest = null;
            foreach (var (row, limit) in s.Waiting(now))
            {
                count++;
                if (limit <= 0) unlimited++;
                else if (Late(row, limit, now)) late++;
                if (oldest == null || row.ScheduledAtUtc < oldest) oldest = row.ScheduledAtUtc;
            }
            return ValueTask.FromResult((now, new Backlog(count, late, unlimited, oldest)));
        }, ct);

    // 只在邮箱内复制不可变的可见引用，排序与分页不占用调度循环。
    private async Task<ExecutionPage> WaitingPageAsync(ExecutionQuery query, CancellationToken ct)
    {
        var rows = await SendAsync<ExecutionRecord[]>(s =>
        {
            var now = s.Now;
            return ValueTask.FromResult(s.Waiting(now).Where(pair => query.Analysis switch
            {
                "overdue" => Late(pair.Row, pair.Limit, now),
                "unlimited" => pair.Limit <= 0,
                _ => true
            }).Select(pair => pair.Row).ToArray());
        }, ct);
        var sorted = rows.Where(query.Matches).OrderBy(e => e.ScheduledAtUtc).ThenBy(e => e.Id).ToArray();
        var page = ExecutionPage.Clamp(query, sorted.Length);
        return new(sorted.Skip((page - 1) * query.PageSize).Take(query.PageSize).ToArray(), sorted.Length, page, query.PageSize);
    }

    /// <summary>只在概览激活时读取初始投影，后续终态由事件流合并。</summary>
    /// <param name="from">自然日分析起点。</param><param name="at">统一的窗口截止点。</param><param name="ct">请求取消令牌。</param>
    /// <returns>授权范围内的轻量记录，不支持该能力的自定义存储返回空。</returns>
    internal async Task<ExecutionFact[]?> AnalysisFactsAsync(DateTimeOffset from, DateTimeOffset at, CancellationToken ct) =>
        _store is IExecutionAnalysisStore store ? await store.ReadFactsAsync(await HistoryScopeAsync(new(), ct), from.AddTicks(-1), at, ct) : null;

    private async Task<ExecutionPage> RankingPageAsync(ExecutionQuery query, CancellationToken ct)
    {
        if (_store is not IExecutionAnalysisStore store) throw new SchedulerValidationException("当前存储不支持执行分析。");
        var end = query.AsOfUtc!.Value;
        var start = query.Analysis == "slow" ? query.AnalysisFromUtc!.Value.AddTicks(-1) : end.AddHours(-24);
        var facts = await store.ReadFactsAsync(query, start, end, ct);
        // 截止点冻结在点击时刻，翻页时不因新执行插入而错行。
        var ranked = query.Analysis switch
        {
            "cost" => facts.Where(e => e.WorkMs.HasValue).OrderByDescending(e => e.WorkMs).ThenByDescending(e => e.Finished),
            "slow" => facts.Where(e => e.DurationMs.HasValue).OrderByDescending(e => e.DurationMs).ThenByDescending(e => e.Finished),
            _ => facts.Where(e => e.Cause != null && (query.Cause == null || query.Cause == e.Cause)).OrderByDescending(e => e.Finished)
        };
        var ids = ranked.ThenByDescending(e => e.Id).Select(e => e.Id).ToArray();
        return await store.RankedPageAsync(query, ids, ct);
    }
}
