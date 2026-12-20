namespace JobOrbit;

/// <summary>内存存储的历史查询和清理，与 MySQL 保持时间边界和排序一致。</summary>
public sealed partial class MemorySchedulerStore : IExecutionHistoryStore, IExecutionAnalysisStore, IExecutionVolumeStore, IJobStatisticsStore, IAlertMaintenance
{
    private readonly Dictionary<Guid, ExecutionRecord> _archive = new();
    // 使用实际迁入时间。补清多年前的历史时，仍应保留完整的冷数据查询窗口。
    private readonly SortedSet<(long Archived, Guid Id)> _archiveClock = [];
    /// <inheritdoc/>
    public Task<StorageFootprint[]> SpaceAsync(CancellationToken ct) => Task.FromResult(Array.Empty<StorageFootprint>());
    /// <inheritdoc/>
    public Task<ExecutionRecord?> ArchivedAsync(Guid id, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_archive.GetValueOrDefault(id));
    }
    /// <inheritdoc/>
    public Task<ExecutionPage> QueryAsync(ExecutionQuery query, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var q = query.Normalize();
        lock (_gate)
        {
            var rows = _executions.Values.Where(q.Matches).ToArray();
            var page = ExecutionPage.Clamp(q, rows.Length);
            var items = rows.OrderByDescending(e => e.CreatedAtUtc).ThenByDescending(e => e.Id)
                .Skip((int)Math.Min(int.MaxValue, q.OffsetForPage(page))).Take(q.PageSize).ToArray();
            return Task.FromResult(new ExecutionPage(items, rows.Length, page, q.PageSize));
        }
    }

    /// <inheritdoc/>
    public Task<ExecutionFact[]> ReadFactsAsync(ExecutionQuery scope, DateTimeOffset from, DateTimeOffset through, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ExecutionRecord[] data;
        lock (_gate)
            data = _executions.Values.Where(r => r.IsTerminal && r.CompletedAtUtc > from &&
                r.CompletedAtUtc <= through && scope.Matches(r)).ToArray();
        return Task.FromResult(data.Select(ExecutionFact.From).ToArray());
    }

    /// <inheritdoc/>
    public Task<ExecutionPage> RankedPageAsync(ExecutionQuery scope, Guid[] ids, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var page = ExecutionPage.Clamp(scope, ids.Length);
        lock (_gate)
        {
            var rows = ids.Skip((page - 1) * scope.PageSize).Take(scope.PageSize)
                .Select(id => _executions.GetValueOrDefault(id)).OfType<ExecutionRecord>().Where(scope.Matches).ToArray();
            return Task.FromResult(new ExecutionPage(rows, ids.Length, page, scope.PageSize));
        }
    }

    /// <inheritdoc/>
    public Task<long[]> CountByTimeAsync(long[] starts, long through, ExecutionQuery scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var counts = new long[starts.Length];
        lock (_gate)
        {
            foreach (var row in _executions.Values)
            {
                var ticks = row.CreatedAtUtc.UtcTicks;
                if (ticks < starts[0] || ticks > through || !scope.Matches(row)) continue;
                var index = Array.BinarySearch(starts, ticks);
                counts[index >= 0 ? index : ~index - 1]++;
            }
        }
        return Task.FromResult(counts);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<JobStatistics>> StatisticsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ExecutionRecord[] snapshot;
        lock (_gate) snapshot = _executions.Values.Where(e => e.IsTerminal && SchedulerAccess.Current?.Contains(e.Snapshot.Group) != false).ToArray();
        var data = snapshot.GroupBy(e => e.JobId).Select(group =>
        {
            var last = group.OrderByDescending(e => e.CompletedAtUtc).ThenByDescending(e => e.Id).First();
            var rows = group.Where(e => e.CreatedAtUtc >= from && e.CreatedAtUtc < to).ToArray();
            return new JobStatistics(group.Key, rows.Length, rows.Count(e => e.Status == ExecutionStatus.Succeeded),
                rows.Count(e => e.Status is ExecutionStatus.Failed or ExecutionStatus.DeadLetter),
                rows.Average(e => e.DurationMs), last.Id, last.Status, last.CompletedAtUtc, group.Where(e => e.Status == ExecutionStatus.Succeeded).Max(e => e.CompletedAtUtc));
        }).ToArray();
        return Task.FromResult<IReadOnlyList<JobStatistics>>(data);
    }

    /// <inheritdoc/>
    public Task<long> PruneAsync(DateTimeOffset before, int batch, CancellationToken ct) =>
        MaintainAsync(before, batch, HistoryCategory.All, false, ct);
    /// <inheritdoc/>
    public Task<long> MaintainAsync(DateTimeOffset before, int batch, HistoryCategory category, bool archive, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (category == HistoryCategory.ArchiveCopies)
            {
                var expired = _archiveClock.TakeWhile(x => x.Archived < before.UtcTicks);
                if (batch == 0) return Task.FromResult(expired.LongCount());
                var targets = expired.Take(batch).ToArray();
                foreach (var item in targets)
                {
                    _archive.Remove(item.Id);
                    _archiveClock.Remove(item);
                }
                return Task.FromResult((long)targets.Length);
            }
            if (category == HistoryCategory.EventReceipts)
            {
                var settled = _events.Values.Where(x => x.SettledAtUtc < before);
                if (batch == 0) return Task.FromResult(settled.LongCount());
                var targets = settled.Take(batch).Select(x => x.Receipt.Id).ToArray();
                foreach (var id in targets) _events.Remove(id);
                return Task.FromResult((long)targets.Length);
            }
            if (category == HistoryCategory.OperationLogs)
            {
                var expired = _operations.Where(x => x.AtUtc < before);
                if (batch == 0) return Task.FromResult(expired.LongCount());
                var operationIds = expired.Take(batch).Select(x => x.Id).ToHashSet();
                return Task.FromResult((long)_operations.RemoveAll(x => operationIds.Contains(x.Id)));
            }
            if (category == HistoryCategory.WorkflowRuns)
            {
                var finished = _workflows.Values.Where(x => x.Status == "Succeeded" && x.DefinitionId != null &&
                    x.CompletedAtUtc < before);
                if (batch == 0) return Task.FromResult(finished.LongCount());
                var targets = finished.Take(batch).Select(x => x.Id).ToArray();
                foreach (var id in targets) _workflows.Remove(id);
                return Task.FromResult((long)targets.Length);
            }
            if (category == HistoryCategory.Alerts)
            {
                // 一条告警可能被多人确认。按告警计数，避免确认行单独留下或重复计入预估。
                var messages = _entries.Where(e => e.Action == "告警" && e.AtUtc < before && e.ProtectedConfig == null);
                if (batch == 0) return Task.FromResult(messages.LongCount());
                var idsToRemove = messages.Take(batch).Select(e => e.Id).ToHashSet();
                _entries.RemoveAll(e => idsToRemove.Contains(e.Id) ||
                    e.Action == "告警确认" && e.Target is { } target && idsToRemove.Contains(target) && e.ProtectedConfig == null);
                return Task.FromResult((long)idsToRemove.Count);
            }
            if (category is HistoryCategory.Audit or HistoryCategory.SpaceSamples)
            {
                var old = _entries.Where(e => e.AtUtc < before && e.ProtectedConfig == null &&
                    (category == HistoryCategory.SpaceSamples ? e.Action == "空间基线" :
                    e.Action is not ("告警" or "告警确认" or "渠道开关" or "空间基线")));
                if (batch == 0) return Task.FromResult(old.LongCount());
                var remove = old.Take(batch).ToHashSet();
                return Task.FromResult((long)_entries.RemoveAll(remove.Contains));
            }
            var rows = _executions.Values.Where(e => e.IsTerminal && e.CompletedAtUtc < before && (category switch
            {
                HistoryCategory.All => e.Status != ExecutionStatus.DeadLetter || e.Review?.State == "resolved",
                HistoryCategory.Success => e.Status == ExecutionStatus.Succeeded,
                HistoryCategory.Failure => e.Status == ExecutionStatus.Failed,
                HistoryCategory.DeadLetter => e.Status == ExecutionStatus.DeadLetter && e.Review?.State == "resolved",
                HistoryCategory.Other => e.Status is ExecutionStatus.Cancelled or ExecutionStatus.Skipped,
                HistoryCategory.Logs => (e.Status != ExecutionStatus.DeadLetter || e.Review?.State == "resolved") &&
                    e.Attempts.Any(a => a.Report?.Logs.Count > 0),
                _ => false
            }));
            if (batch == 0) return Task.FromResult(rows.LongCount());
            var ids = rows.Take(batch).Select(e => e.Id).ToArray();
            if (RetiredKeyDays > 0 && category != HistoryCategory.Logs)
            {
                // 只释放此实例在显式配置下退休的键，既存永久键和活动执行不受影响。
                var now = Clock.GetUtcNow().UtcTicks;
                for (var i = 0; i < batch && _keyExpirations.TryPeek(out _, out var expiry) && expiry <= now; i++)
                    _fireKeys.Remove(_keyExpirations.Dequeue());
                _keyCount = _fireKeys.Count;
            }
            // 去重索引独立保留，仅移除体积较大的执行快照。
            foreach (var id in ids)
            {
                var row = _executions[id];
                if (category == HistoryCategory.Logs)
                    _executions[id] = row with { Version = row.Version + 1, Attempts = [.. row.Attempts.Select(a => a.Report == null ? a : a with { Report = a.Report with { Logs = [] } })] };
                else
                {
                    if (archive)
                    {
                        _archive[id] = row;
                        _archiveClock.Add((Clock.GetUtcNow().UtcTicks, id));
                    }
                    _executions.Remove(id);
                    if (RetiredKeyDays > 0) _keyExpirations.Enqueue(row.FireKey, Clock.GetUtcNow().AddDays(RetiredKeyDays).UtcTicks);
                }
            }
            return Task.FromResult((long)ids.Length);
        }
    }

    /// <inheritdoc/>
    public Task<Guid?> ResolveAsync(string key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<Guid?>(_fireKeys.TryGetValue(key, out var id) ? id : null);
    }
}
