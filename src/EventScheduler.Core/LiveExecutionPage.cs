namespace EventScheduler;

/// <summary>单个面板当前查询的分页边界。只保留行标识和排序键，避免为每个连接缓存整页日志。</summary>
internal sealed class LiveExecutionPage(ExecutionQuery query, ExecutionPage initial)
{
    internal bool IsBacklog => query.IsBacklog;
    internal Guid Id { get; } = Guid.NewGuid();
    private int _page = initial.Page;
    private long _total = initial.Total;
    private Key[] _rows = initial.Items.Select(Key.From).ToArray();

    /// <summary>与存储的创建时间和标识倒序索引保持相同的精度。</summary>
    private readonly record struct Key(Guid Id, DateTimeOffset Created, long Version)
    {
        /// <summary>仅摘取排序、去重和版本比较需要的字段。</summary>
        /// <param name="row">执行快照。</param><returns>轻量索引项。</returns>
        internal static Key From(ExecutionRecord row) => new(row.Id, row.CreatedAtUtc, row.Version);
    }

    /// <summary>只在成员变化时发送当前窗口的标识顺序，补齐从相邻页移入的少量行。</summary>
    internal sealed record Patch(Guid WindowId, long Total, int Page, Guid[] Ids, ExecutionRecord[] Fill);

    /// <summary>普通状态更新完全在内存中处理。只有跨页移位或删除留下空位时才需要读取边界。</summary>
    /// <param name="engine">执行与初始请求相同授权的历史读取。</param>
    /// <param name="changes">按执行标识合并后的已提交变更。</param>
    /// <param name="ct">连接取消令牌。</param><returns>成员或总数变化时返回窗口增量。</returns>
    internal async Task<Patch?> ApplyAsync(SchedulerEngine engine, IEnumerable<SchedulerChanges.ExecutionUpdate> changes, CancellationToken ct)
    {
        // 排行页冻结完成时间边界，复核等更新仍按行标识透传。积压按计划时间排序，直接从内存队列补位。
        if (query.IsRanking) return null;
        if (query.IsBacklog)
        {
            var page = await engine.QueryHistoryAsync(query with { Page = _page }, ct);
            var keys = page.Items.Select(Key.From).ToArray();
            if (page.Total == _total && keys.SequenceEqual(_rows)) return null;
            var known = _rows.Select(k => k.Id).Concat(changes.Select(c => c.Row.Id)).ToHashSet();
            _rows = keys;
            _page = page.Page;
            _total = page.Total;
            return new(Id, _total, _page, keys.Select(k => k.Id).ToArray(), page.Items.Where(r => !known.Contains(r.Id)).ToArray());
        }
        var rows = _rows.ToDictionary(x => x.Id);
        var shifted = 0;
        var changed = false;
        var first = _rows.FirstOrDefault();
        foreach (var (row, before) in changes)
        {
            var present = rows.TryGetValue(row.Id, out var key);
            if (present && key.Version >= row.Version) continue;
            var matches = query.Matches(row);
            var preceded = _page > 1 && (row.CreatedAtUtc > first.Created ||
                row.CreatedAtUtc == first.Created && row.Id.CompareTo(first.Id) > 0);
            // 同一批内先创建后结束的执行在活动视图中从未占位。终态复核不改变原有耗时。
            var was = present || before.HasValue && query.Matches(row with
            {
                Status = before.Value,
                CompletedAtUtc = before == row.Status ? row.CompletedAtUtc : null
            });
            if (present && !matches) rows.Remove(row.Id);
            if (matches && !preceded) rows[row.Id] = Key.From(row);
            if (was == matches) continue;
            var difference = matches ? 1 : -1;
            _total = Math.Max(0, _total + difference);
            if (preceded) shifted += difference;
            changed = true;
        }
        if (!changed) return null;
        var next = ExecutionPage.Clamp(query with { Page = _page }, _total);
        var offset = query.OffsetForPage(next);
        var size = (int)Math.Min(query.PageSize, _total - offset);
        var ordered = rows.Values.OrderByDescending(x => x.Created).ThenByDescending(x => x.Id)
            .Skip(Math.Max(0, -shifted)).Take(size).ToList();
        ExecutionRecord[] fill = [];
        // 页首插入或页尾移出只取得相邻的缺口。单次调度即使同时创建多条执行也不必读取整页。
        var head = Math.Clamp(shifted, 0, size);
        var missing = head > 0 ? head : size - ordered.Count;
        if (next == _page && missing > 0 && ordered.Count + missing >= size)
        {
            var index = head > 0 ? offset : offset + ordered.Count;
            var edge = await engine.QueryHistoryAsync(query with
            {
                Page = 1, PageSize = missing, WindowOffset = index
            }, ct);
            if (edge.Total == _total && edge.Items.Count == missing)
            {
                ordered.InsertRange(head > 0 ? 0 : ordered.Count, edge.Items.Select(Key.From));
                fill = edge.Items.ToArray();
                shifted = 0;
            }
        }
        if (next != _page || shifted > 0 || ordered.Count < size || ordered.DistinctBy(x => x.Id).Count() != ordered.Count)
        {
            // 末页清空或补位期间发生并发变更时，只校正用户所在页，并剔除客户端已有的版本。
            var corrected = await engine.QueryHistoryAsync(query with { Page = next }, ct);
            next = corrected.Page;
            _total = corrected.Total;
            ordered = corrected.Items.Select(Key.From).ToList();
            fill = corrected.Items.Where(e => !rows.TryGetValue(e.Id, out var known) || known.Version < e.Version).ToArray();
        }
        _page = next;
        _rows = ordered.Take(query.PageSize).ToArray();
        return new(Id, _total, next, _rows.Select(r => r.Id).ToArray(), fill);
    }
}
