namespace JobOrbit;

/// <summary>每个面板连接只保留一个计划页。调度提交只推进版本，分页补位与差异计算由事件流执行。</summary>
internal sealed class LiveDelayedPlans(DelayedPlanQuery query)
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly TaskCompletionSource _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DelayedPlanPage? _page;

    /// <summary>先登记窗口再读取基线，防止读取过程中到达的最后一条变更丢失。</summary>
    /// <param name="engine">当前调度器。</param><param name="ct">查询中断令牌。</param>
    /// <returns>带订阅标识的初始页。</returns>
    internal async Task<DelayedPlanPage> OpenAsync(SchedulerEngine engine, CancellationToken ct)
    {
        try
        {
            _page = await engine.DelayedPlansAsync(query, ct);
            return _page with { WindowId = _id };
        }
        finally { _opened.TrySetResult(); }
    }

    /// <summary>仅索引改变后校正页码，补发新增、移动入页和发生变化的摘要。</summary>
    /// <param name="engine">与初始页共享的调度器。</param><param name="ct">连接中断令牌。</param>
    /// <returns>有变化时返回记录顺序与增量，否则为空。</returns>
    internal async Task<object?> ApplyAsync(SchedulerEngine engine, CancellationToken ct)
    {
        await _opened.Task.WaitAsync(ct);
        var old = _page;
        if (old == null || old.Revision == engine.PlanRevision) return null;
        var page = await engine.DelayedPlansAsync(query with { Page = old.Page }, ct);
        _page = page;
        if (old.Total == page.Total && old.Items.SequenceEqual(page.Items)) return null;
        var rows = old.Items.ToDictionary(p => p.Id);
        return new
        {
            WindowId = _id, page.Page, page.Total, Ids = page.Items.Select(p => p.Id),
            Fill = page.Items.Where(p => rows.GetValueOrDefault(p.Id) != p)
        };
    }
}
