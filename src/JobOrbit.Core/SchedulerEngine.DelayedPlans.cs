using System.Collections.Immutable;

namespace JobOrbit;

/// <summary>面板只读摘要。Id 对预约是执行 ID，对尚未触发的单次规则是触发器 ID。</summary>
public sealed record DelayedPlan(Guid Id, Guid JobId, long Version, DateTimeOffset ScheduledAtUtc,
    string Source, DateTimeOffset? CreatedAtUtc = null, Guid? RequestId = null, bool Paused = false)
{
    /// <summary>调用方显式传入的业务引用，供授权范围内定位预约。</summary>
    public BusinessReference? Business { get; init; }
    public DateTimeOffset? OriginalDueAtUtc { get; init; }
    // 只用于权限判断，不向客户端发送快照参数或分组。
    internal string? SnapshotGroup { get; init; }
    // 仅显示用户填写的业务名称，不能从请求 URL、参数或请求头推导摘要。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? HttpName { get; init; }
}

/// <summary>延迟计划页的筛选条件，搜索匹配执行、触发器和预约请求标识。</summary>
public sealed record DelayedPlanQuery(int Page = 1, int PageSize = 15, Guid? JobId = null, string? Source = null, string? Search = null);

/// <summary>返回对齐服务端时钟的有界窗口，连接只需保留当前页。</summary>
public sealed record DelayedPlanPage(DateTimeOffset NowUtc, DelayedPlan[] Items, int Page, int PageSize, int Total)
{
    internal long Revision { get; init; }
    public Guid? WindowId { get; init; }
}

/// <summary>调度线程增量维护有序索引，管理请求在调度线程之外读取不可变快照。</summary>
public sealed partial class SchedulerEngine
{
    // 同一秒的大量订单必须可稳定翻页，执行时间相同也不能互相覆盖。
    private readonly ImmutableSortedSet<DelayedPlan>.Builder _plans = ImmutableSortedSet.CreateBuilder<DelayedPlan>(
        Comparer<DelayedPlan>.Create((a, b) => a.ScheduledAtUtc != b.ScheduledAtUtc
            ? a.ScheduledAtUtc.CompareTo(b.ScheduledAtUtc) : a.Id.CompareTo(b.Id)));
    private readonly ImmutableDictionary<Guid, string>.Builder _planGroups = ImmutableDictionary.CreateBuilder<Guid, string>();
    private long _planRevision;
    internal long PlanRevision => Interlocked.Read(ref _planRevision);

    private void IndexPlanJob(JobRecord job, JobRecord? old)
    {
        if (old?.Definition.Group != job.Definition.Group)
        {
            _planGroups[job.Id] = job.Definition.Group;
            if (old != null) Interlocked.Increment(ref _planRevision);
        }
        // 回收站任务不再触发单次规则，但已经受理的预约仍需保留到判定跳过或取消。
        if (old == null || (old.Status == JobStatus.Deleted) == (job.Status == JobStatus.Deleted) ||
            !_triggersByJob.TryGetValue(job.Id, out var ids)) return;
        foreach (var id in ids)
            if (_triggers[id].Definition.Kind == TriggerKind.Once)
                IndexOnce(_triggers[id], _triggers[id]);
    }

    private void IndexOnce(TriggerRecord rule, TriggerRecord? old)
    {
        if (old?.Definition.Kind != TriggerKind.Once && rule.Definition.Kind != TriggerKind.Once) return;
        var changed = false;
        if (old?.Definition.Kind == TriggerKind.Once && old.NextAtUtc is { } previous)
            changed = _plans.Remove(new(old.Id, old.JobId, old.Version, previous, "once"));
        if (rule.Definition.Kind == TriggerKind.Once && rule.NextAtUtc is { } next &&
            rule.Status != TriggerStatus.Deleted && _jobs[rule.JobId].Status != JobStatus.Deleted)
            changed |= _plans.Add(new(rule.Id, rule.JobId, rule.Version, next, "once", Paused: rule.Status == TriggerStatus.Paused));
        if (changed) Interlocked.Increment(ref _planRevision);
    }

    private void IndexReservation(ExecutionRecord row, ExecutionRecord? previous)
    {
        if (previous?.Status == ExecutionStatus.Delayed)
            _plans.Remove(new(previous.Id, previous.JobId, previous.Version, previous.ScheduledAtUtc, ""));
        if (row.Status == ExecutionStatus.Delayed)
        {
            var source = row.FireKey.StartsWith("scheduled:", StringComparison.Ordinal) ? "scheduled" : "manual";
            var key = row.FireKey.AsSpan(row.FireKey.LastIndexOf(':') + 1);
            _plans.Add(new(row.Id, row.JobId, row.Version, row.ScheduledAtUtc, source, row.CreatedAtUtc,
                Guid.TryParseExact(key, "N", out var requestId) ? requestId : null)
            {
                SnapshotGroup = row.Snapshot.Group, Business = row.Business,
                OriginalDueAtUtc = row.ReservationChanges.FirstOrDefault()?.OldDueAtUtc,
                HttpName = _jobs[row.JobId].HttpReservationsOnly ? row.Snapshot.Name : null
            });
        }
        Interlocked.Increment(ref _planRevision);
    }

    /// <summary>按执行时间分页读取单次计划，无筛选的全局查询直接按排序树中的位置访问。</summary>
    /// <param name="ct">调用方取消令牌。</param><param name="query">页码、行数与可选过滤条件。</param>
    /// <returns>授权范围内最多一百条摘要，不访问历史存储。</returns>
    public async Task<DelayedPlanPage> DelayedPlansAsync(DelayedPlanQuery? query = null, CancellationToken ct = default)
    {
        query ??= new();
        if (query.Page < 1 || query.PageSize is < 1 or > 100 || query.Search?.Length > 64 ||
            query.Source is not (null or "" or "scheduled" or "manual" or "once"))
            throw new SchedulerValidationException("延迟计划分页参数或筛选条件无效。");
        var access = SchedulerAccess.Current;
        // 只交换不可变引用，不在调度线程内排序、复制整个队列或为每个连接建立完整镜像。
        var (plans, groups, revision, now) = await SendAsync(s =>
            ValueTask.FromResult((s._plans.ToImmutable(), s._planGroups.ToImmutable(), s.PlanRevision, s.Now)), ct);
        var size = query.PageSize;
        var term = query.Search?.Trim();
        var search = term?.Replace("-", "");
        var total = plans.Count;
        var page = Math.Min(query.Page, Math.Max(1, (total - 1) / size + 1));
        var offset = (page - 1) * size;
        var items = new List<DelayedPlan>(size);
        if (access is not { Global: false } && !query.JobId.HasValue && string.IsNullOrEmpty(query.Source) &&
            string.IsNullOrEmpty(term))
        {
            for (var i = offset; i < total && items.Count < size; i++) items.Add(plans[i]);
        }
        else
        {
            var allowed = access is { Global: false } ? access.Groups.ToHashSet(StringComparer.Ordinal) : null;
            total = 0;
            foreach (var plan in plans)
            {
                ct.ThrowIfCancellationRequested();
                if (query.JobId.HasValue && query.JobId != plan.JobId ||
                    !string.IsNullOrEmpty(query.Source) && query.Source != plan.Source ||
                    allowed != null && (!allowed.Contains(groups[plan.JobId]) ||
                        plan.SnapshotGroup != null && !allowed.Contains(plan.SnapshotGroup)) ||
                    !string.IsNullOrEmpty(term) && plan.Business?.Key.Contains(term, StringComparison.OrdinalIgnoreCase) != true &&
                        plan.Business?.Kind.Contains(term, StringComparison.OrdinalIgnoreCase) != true &&
                        !(search!.Length > 0 && (MatchesId(plan.Id, search) || plan.RequestId is { } id && MatchesId(id, search)))) continue;
                // 页数收缩时保留最后一个有效页，内存消耗只与页大小有关。
                if (total <= offset && total % size == 0) items.Clear();
                if (total / size <= page - 1) items.Add(plan);
                total++;
            }
            page = Math.Min(page, Math.Max(1, (total - 1) / size + 1));
        }
        return new(now, items.ToArray(), page, size, total) { Revision = revision };
    }

    // 过滤订单号时避免为每条计划分配 GUID 字符串。
    private static bool MatchesId(Guid id, string search)
    {
        Span<char> buffer = stackalloc char[32];
        return id.TryFormat(buffer, out _, "N") && buffer.Contains(search, StringComparison.OrdinalIgnoreCase);
    }
}
