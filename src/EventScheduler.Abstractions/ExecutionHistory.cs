namespace EventScheduler;

/// <summary>按记录创建时间筛选执行历史。起点包含、终点排除，便于连续日期区间无重复拼接。</summary>
public sealed record ExecutionQuery(Guid? JobId = null, ExecutionStatus? Status = null,
    DateTimeOffset? FromUtc = null, DateTimeOffset? ToUtc = null, string? Search = null,
    int Page = 1, int PageSize = 15, Guid? TriggerId = null, long? MinDurationMs = null, long? MaxDurationMs = null,
    string? View = null, string? Analysis = null, DateTimeOffset? AsOfUtc = null, string? Cause = null, DateTimeOffset? AnalysisFromUtc = null)
{
    // 只有引擎可以开启批量投影，普通分页仍限制为 100。存储可在反序列化前丢弃大字段。
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ExportSummary { get; internal init; }
    internal const int ExportLimit = 5000;
    internal bool IsBacklog => Analysis is "waiting" or "overdue" or "unlimited";
    internal bool IsRanking => Analysis is "cost" or "reasons" or "slow";
    // 仅由服务端授权逻辑赋值，不接受客户端提供的范围。
    public Guid[]? AllowedJobs { get; init; }
    public string[]? AllowedGroups { get; init; }
    // 仅允许调度器内部为跨页补位指定偏移量，外部查询仍按校正后的整页定位。
    internal long? WindowOffset { get; init; }

    /// <summary>按当前请求类型计算历史存储的偏移量，增量补位只读取缺失的相邻记录。</summary>
    /// <param name="page">按总条数校正后、从一开始的页码。</param><returns>从零开始的记录偏移量。</returns>
    public long OffsetForPage(int page) => WindowOffset ?? (long)(page - 1) * PageSize;

    /// <summary>内存查询与实时窗口共用同一组筛选边界，授权范围由服务端指定。</summary>
    /// <param name="e">待匹配的执行记录。</param><returns>是否属于本次查询结果。</returns>
    internal bool Matches(ExecutionRecord e) =>
        (AllowedJobs == null || AllowedJobs.Contains(e.JobId)) &&
        (AllowedGroups == null || AllowedGroups.Contains(e.Snapshot.Group)) &&
        (!JobId.HasValue || e.JobId == JobId) && (!TriggerId.HasValue || e.TriggerId == TriggerId)
        && (View != "failures" || e.Status is ExecutionStatus.Failed or ExecutionStatus.DeadLetter)
        && (View != "active" || !e.IsTerminal)
        && (!MinDurationMs.HasValue || e.DurationMs >= MinDurationMs)
        && (!MaxDurationMs.HasValue || e.DurationMs <= MaxDurationMs)
        && (!Status.HasValue || e.Status == Status)
        && (!FromUtc.HasValue || e.CreatedAtUtc >= FromUtc)
        && (!ToUtc.HasValue || e.CreatedAtUtc < ToUtc)
        && (string.IsNullOrEmpty(Search) || e.Snapshot.Key.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || e.Snapshot.Name?.Contains(Search, StringComparison.OrdinalIgnoreCase) == true
            || e.Id.ToString().Contains(Search, StringComparison.OrdinalIgnoreCase));

    /// <summary>限制单次返回量并校验时间范围，避免大查询占用调度资源。</summary>
    /// <returns>规范化后的查询参数。</returns>
    public ExecutionQuery Normalize()
    {
        if (Page < 1 || PageSize < 1 || PageSize > (ExportSummary ? ExportLimit : 100) || Search?.Length > 128 ||
            Status is { } status && !Enum.IsDefined(status) || FromUtc >= ToUtc || MinDurationMs is < 0 || MaxDurationMs is < 0
            || MinDurationMs > MaxDurationMs || View is not (null or "" or "failures" or "active"))
            throw new SchedulerValidationException("请检查分页参数、状态、耗时和起止时间。");
        if (Analysis != null && !IsBacklog && !IsRanking ||
            IsRanking && (AsOfUtc == null || AsOfUtc.Value.UtcDateTime.Year < 2) ||
            Analysis is "cost" or "slow" && JobId == null ||
            Analysis == "slow" && (AnalysisFromUtc == null || AnalysisFromUtc > AsOfUtc || AnalysisFromUtc < AsOfUtc!.Value.AddDays(-8)) ||
            Cause != null && (Analysis != "reasons" || !ExecutionFact.Causes.Contains(Cause)))
            throw new SchedulerValidationException("概览分析条件无效。");
        return this with { Search = Search?.Trim() };
    }
}

/// <summary>任务时间段统计按创建时间归属，最新结果单独取最近完成的终态，不受统计窗口截断。</summary>
public sealed record JobStatistics(Guid JobId, long Total, long Succeeded, long Failed, double? AverageMs,
    Guid? LastId, ExecutionStatus? LastStatus, DateTimeOffset? LastCompletedAtUtc, DateTimeOffset? LastSuccessAtUtc = null);

/// <summary>可选聚合能力，第三方存储可独立于历史分页逐步实现。</summary>
public interface IJobStatisticsStore
{
    /// <summary>一次性汇总所有任务，避免逐任务读取大体积执行报告。</summary>
    /// <param name="from">创建时间下界，包含。</param><param name="to">创建时间上界，不包含。</param>
    /// <param name="ct">取消令牌。</param><returns>已有终态的任务统计。</returns>
    Task<IReadOnlyList<JobStatistics>> StatisticsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct);
}

/// <summary>存储层返回的分页结果，数据量变少时以服务端校正后的页码为准。</summary>
public sealed record ExecutionPage(IReadOnlyList<ExecutionRecord> Items, long Total, int Page, int PageSize)
{
    /// <summary>删除或过滤后将页码收敛到最后一页。</summary>
    /// <param name="query">已校验的查询。</param><param name="total">符合筛选的总数。</param>
    /// <returns>从一开始的页码。</returns>
    public static int Clamp(ExecutionQuery query, long total) =>
        (int)Math.Min(query.Page, Math.Max(1L, (total + query.PageSize - 1) / query.PageSize));
}

/// <summary>历史存储扩展，由内存和 MySQL 实现。旧的第三方存储无需改变调度接口。</summary>
public interface IExecutionHistoryStore
{
    /// <summary>按稳定顺序读取一页执行记录。</summary>
    /// <param name="query">已校验的查询条件。</param><param name="ct">取消令牌。</param><returns>记录及总数。</returns>
    Task<ExecutionPage> QueryAsync(ExecutionQuery query, CancellationToken ct);

    /// <summary>清理已结束的执行记录并保留触发键，避免旧事件重投。</summary>
    /// <param name="before">完成时间上界。</param><param name="batch">零表示只统计。</param>
    /// <param name="ct">取消令牌。</param><returns>符合条件或实际清理的数量。</returns>
    Task<long> PruneAsync(DateTimeOffset before, int batch, CancellationToken ct);

    /// <summary>同时检查在线与已清理的触发键。</summary>
    /// <param name="key">稳定触发键。</param><param name="ct">取消令牌。</param><returns>已有执行标识，未命中时为空。</returns>
    Task<Guid?> ResolveAsync(string key, CancellationToken ct);
}
