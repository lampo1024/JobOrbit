using System.Globalization;

namespace EventScheduler;

/// <summary>补跑管理与增量推送共用的明细，不向列表发送原始参数、日志或响应正文。</summary>
public sealed record BackfillItem(Guid Id, Guid JobId, Guid BatchId, long Version, string Key, string? Name,
    bool ByRule, int Limit, int? Size, DateTimeOffset CreatedAtUtc, DateTimeOffset ScheduledAtUtc,
    ExecutionStatus Status, int Attempt, long? DurationMs, bool IsTerminal)
{
    /// <summary>旧版单日和不限并发的补跑仅在幂等键末尾保留请求 ID。</summary>
    /// <param name="row">已通过授权筛选的执行。</param><returns>非补跑记录返回空。</returns>
    public static BackfillItem? From(ExecutionRecord row)
    {
        if (!row.FireKey.StartsWith("backfill:", StringComparison.Ordinal) ||
            !Guid.TryParseExact(row.FireKey.AsSpan(row.FireKey.LastIndexOf(':') + 1), "N", out var id)) return null;
        return new(row.Id, row.JobId, id, row.Version, row.Snapshot.Key, row.Snapshot.Name, row.TriggerId.HasValue,
            row.BatchLimit, row.BatchSize, row.CreatedAtUtc, row.ScheduledAtUtc, row.Status, row.Attempt, row.DurationMs, row.IsTerminal);
    }

    /// <summary>用固定长度的时间与执行标识排序，避免同一时刻的不同批次跨页丢失。</summary>
    /// <returns>与 MySQL 内的游标相同的可排序字符串。</returns>
    public string Cursor() => CreatedAtUtc.UtcTicks.ToString("D19", CultureInfo.InvariantCulture) + Id.ToString("N");
}

/// <summary>按整批分页，批次明细不在分页边界被截断。</summary>
public sealed record BackfillPage(BackfillItem[] Items, string? Before)
{
    public const int PageSize = 25;
}

/// <summary>独立读取补跑明细的存储扩展。过滤需要同时考虑任务当前分组及执行快照。</summary>
public interface IBackfillHistory
{
    /// <summary>按任务和请求标识分批，读取游标之前的完整批次。</summary>
    /// <param name="scope">引擎提供的授权范围。</param><param name="before">上一页返回的游标。</param>
    /// <param name="ct">查询取消令牌。</param><returns>一页可见的补跑记录。</returns>
    Task<BackfillPage> ReadBackfillsAsync(ExecutionQuery scope, string? before, CancellationToken ct);
}
