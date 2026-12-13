namespace EventScheduler;

/// <summary>概览和历史共用的终态投影。只保留排名、去重和滑动窗口需要的字段，不带业务参数或日志。</summary>
public readonly record struct ExecutionFact(Guid Id, Guid JobId, DateTimeOffset Finished, long? WorkMs, long RetryMs, string? Cause, long? DurationMs)
{
    internal static readonly string[] Causes = ["timeout", "http4xx", "http5xx", "validation", "handler", "unknown"];

    /// <summary>按尝试分别累计占用时间，最后一次尝试决定失败分类。旧数据仅在有明确超时枚举时归类。</summary>
    /// <param name="row">存储中的完整执行或刚提交的终态。</param><returns>单次执行的工作量和失败原因。</returns>
    public static ExecutionFact From(ExecutionRecord row)
    {
        var attempts = row.Attempts;
        var last = attempts.IsDefaultOrEmpty ? null : attempts[^1];
        var cause = Failure(row.Status, last?.Outcome, last?.FailureKind);
        long work = 0, retry = 0;
        if (last != null)
            foreach (var attempt in attempts)
            {
                var ms = Math.Max(0, (attempt.FinishedAtUtc - attempt.StartedAtUtc).Ticks / TimeSpan.TicksPerMillisecond);
                work += ms;
                if (attempt.Number > 1) retry += ms;
            }
        return new(row.Id, row.JobId, row.CompletedAtUtc ?? default, last == null ? row.DurationMs : work, retry, cause, row.DurationMs);
    }

    /// <summary>只允许稳定的分类键进入统计。成功和取消不继承上次失败原因。</summary>
    /// <param name="status">执行终态。</param><param name="outcome">最后一次尝试结果。</param>
    /// <param name="kind">最后一次尝试记录的分类。</param><returns>分类键或空。</returns>
    public static string? Failure(ExecutionStatus status, AttemptOutcome? outcome, string? kind) =>
        status is not (ExecutionStatus.Failed or ExecutionStatus.DeadLetter) ? null :
        outcome == AttemptOutcome.TimedOut ? "timeout" : kind != null && Causes.Contains(kind) ? kind : "unknown";
}

/// <summary>存储在权限范围内读取指定时间范围的轻量投影，概览和下钻页共用相同的结束时间条件。</summary>
public interface IExecutionAnalysisStore
{
    /// <summary>按完成时间读取轻量投影，左开右闭。</summary>
    /// <param name="scope">当前账号可见任务及可选筛选条件。</param><param name="from">窗口起点。</param><param name="through">窗口截止点。</param>
    /// <param name="ct">取消令牌。</param><returns>不含请求、日志及结果原文的分析记录。</returns>
    Task<ExecutionFact[]> ReadFactsAsync(ExecutionQuery scope, DateTimeOffset from, DateTimeOffset through, CancellationToken ct);

    /// <summary>从对应排名的执行标识中继续按一般历史条件过滤并分页。</summary>
    /// <param name="scope">已授权的筛选条件。</param><param name="ids">按匹配排名排列的执行标识。</param>
    /// <param name="ct">取消令牌。</param><returns>当前页明细和匹配总量。</returns>
    Task<ExecutionPage> RankedPageAsync(ExecutionQuery scope, Guid[] ids, CancellationToken ct);
}
