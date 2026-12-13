namespace EventScheduler;

/// <summary>内存模式与 MySQL 沿用相同的补跑分组键和游标顺序。</summary>
public sealed partial class MemorySchedulerStore : IBackfillHistory
{
    /// <inheritdoc/>
    public Task<BackfillPage> ReadBackfillsAsync(ExecutionQuery scope, string? before, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ExecutionRecord[] rows;
        lock (_gate) rows = _executions.Values.Where(e => e.FireKey.StartsWith("backfill:", StringComparison.Ordinal)).ToArray();
        var groups = rows.Where(scope.Matches).Select(BackfillItem.From).OfType<BackfillItem>()
            .GroupBy(x => (x.JobId, x.BatchId))
            .Select(g => new { Key = g.Select(x => x.Cursor()).Min(StringComparer.Ordinal), Items = g })
            .Where(g => before == null || string.CompareOrdinal(g.Key, before) < 0)
            .OrderByDescending(g => g.Key, StringComparer.Ordinal).Take(BackfillPage.PageSize + 1).ToArray();
        return Task.FromResult(new BackfillPage(groups.Take(BackfillPage.PageSize).SelectMany(g => g.Items).ToArray(),
            groups.Length > BackfillPage.PageSize ? groups[^2].Key : null));
    }
}
