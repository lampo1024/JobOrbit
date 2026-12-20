namespace JobOrbit;

/// <summary>规则补跑预览。版本参与提交校验，防止确认时使用已修改的规则。</summary>
public sealed record SlotRange(Guid TriggerId, DateTimeOffset FromUtc, DateTimeOffset ToUtc, long Version);

/// <summary>
/// 规则预览摘要。Items 只保留前一批供查看，Count 是整个时间段的匹配数，Truncated 表示计数仅为下界。
/// 管理面板按服务端时钟区分未来计划，提交仍由 RunPlanAsync 重新校验完整范围。
/// </summary>
public sealed record BackfillPreview(DateTimeOffset[] Items, int Count, bool Truncated,
    DateTimeOffset NowUtc, int MaxPoints, bool CanSubmit);

/// <summary>在单写者中计算有上限的候选时间，并约束同一补跑批次的执行顺序。</summary>
public sealed partial class SchedulerEngine
{
    /// <summary>按完整批次读取已受理的日期及触发器补跑。读取前后均核对任务可见范围。</summary>
    /// <param name="before">上一页游标，首次为空。</param><param name="ct">取消令牌。</param>
    /// <returns>仅含执行摘要的一页记录。</returns>
    public async Task<BackfillPage> BackfillsAsync(string? before = null, CancellationToken ct = default)
    {
        if (before != null && (before.Length != 51 || !before.All(char.IsAsciiHexDigit)))
            throw new SchedulerValidationException("补跑批次游标无效。");
        if (_store is not IBackfillHistory store) throw new SchedulerValidationException("当前存储不支持补跑查询。");
        var scope = await HistoryScopeAsync(new(), ct);
        var page = await store.ReadBackfillsAsync(scope, before, ct);
        if (scope.AllowedJobs != null)
        {
            var visible = (await ListJobsAsync(ct)).Select(j => j.Id).ToHashSet();
            if (page.Items.Any(x => !visible.Contains(x.JobId))) throw new SchedulerAccessDeniedException();
        }
        return page;
    }

    // 一次补跑最多创建 100 条执行。只读预览可统计更大范围，但秒级规则也不能无界枚举。
    private const int BackfillPointLimit = 100;
    private const int PreviewCountLimit = 10_000;

    /// <summary>保留旧接口的校验与数组返回值，仅预检符合补跑时间、数量限制的历史计划点。</summary>
    /// <param name="jobId">所属任务。</param><param name="range">规则及起止时刻。</param>
    /// <param name="ct">取消令牌。</param><returns>按时间升序排列的计划点。</returns>
    public Task<DateTimeOffset[]> PreviewBackfillAsync(Guid jobId, SlotRange range, CancellationToken ct = default)
        => SendAsync<DateTimeOffset[]>(s => ValueTask.FromResult(s.BackfillSlots(jobId, range)), ct);

    /// <summary>按触发器快照统计历史和未来的计划点，计算期间不占用调度线程，也不创建执行。</summary>
    /// <param name="jobId">当前账号可见的任务。</param><param name="range">包括起止时刻的预览区间和规则版本。</param>
    /// <param name="ct">取消预览的令牌。</param><returns>有限的计划点样本、计数和整段是否可以提交。</returns>
    public async Task<BackfillPreview> PreviewBackfillRangeAsync(Guid jobId, SlotRange range, CancellationToken ct = default)
    {
        var rule = await SendAsync<TriggerRecord>(s => ValueTask.FromResult(s.BackfillRule(jobId, range)), ct);
        var items = new List<DateTimeOffset>(BackfillPointLimit);
        var count = 0;
        var truncated = false;
        // 预览独享计算器，不能在调度线程外读写引擎的 Cron 缓存。
        foreach (var next in EnumerateSlots(rule, range, new TriggerCalculator([])))
        {
            ct.ThrowIfCancellationRequested();
            if (count == PreviewCountLimit) { truncated = true; break; }
            if (count < BackfillPointLimit) items.Add(next);
            count++;
        }
        return await SendAsync<BackfillPreview>(s =>
        {
            // 计算期间可能发生迁组、规则编辑、任务暂停或并发策略调整。
            s.BackfillRule(jobId, range);
            var job = s._jobs[jobId];
            var max = job.Definition.Concurrency is ConcurrencyPolicy.SkipIfRunning or ConcurrencyPolicy.ReplaceRunning
                ? 1 : BackfillPointLimit;
            var now = s.Now;
            var canSubmit = job.Status == JobStatus.Active && range.ToUtc <= now && count > 0 && count <= max && !truncated;
            return ValueTask.FromResult(new BackfillPreview(items.ToArray(), count, truncated, now, max, canSubmit));
        }, ct);
    }

    // 预览和提交都按规则代数校验，普通触发推进游标不会使预览过期。
    private TriggerRecord BackfillRule(Guid jobId, SlotRange range)
    {
        GetJob(jobId);
        var t = GetTrigger(range.TriggerId);
        if (t.JobId != jobId || t.Status == TriggerStatus.Deleted || t.Generation != range.Version)
            throw new SchedulerValidationException("规则已变更或不属于此任务，请重新选择。");
        if (range.FromUtc > range.ToUtc)
            throw new SchedulerValidationException("开始时间不能晚于结束时间。");
        if (range.FromUtc.UtcDateTime.Year < 2000 || range.ToUtc.UtcDateTime.Year > 9980)
            throw new SchedulerValidationException("请选择 2000 至 9980 年之间的时间。");
        if (range.ToUtc - range.FromUtc > TimeSpan.FromDays(31))
            throw new SchedulerValidationException("时间段最长 31 天，请缩小时间范围。");
        return t;
    }

    // 写入路径从不信任预览结果。第 101 个点直接拒绝整个批次，不以截断方式执行。
    private DateTimeOffset[] BackfillSlots(Guid jobId, SlotRange range)
    {
        var t = BackfillRule(jobId, range);
        if (range.ToUtc > Now)
            throw new SchedulerValidationException("只能补跑历史计划点，结束时间不能晚于当前时间。");
        var slots = EnumerateSlots(t, range, _calculator).Take(BackfillPointLimit + 1).ToArray();
        if (slots.Length > BackfillPointLimit) throw new SchedulerValidationException("计划点超过 100 个，请缩小时间范围。");
        if (slots.Length == 0) throw new SchedulerValidationException("该时间段内没有符合规则的计划点。");
        return slots;
    }

    // 共用闭区间计算，避免界面展示与提交时的时区、日历过滤或固定频率相位不一致。
    private static IEnumerable<DateTimeOffset> EnumerateSlots(TriggerRecord t, SlotRange range, TriggerCalculator calculator)
    {
        var d = t.Definition;
        var from = range.FromUtc.ToUniversalTime();
        var to = range.ToUtc.ToUniversalTime();
        if (d.StartAtUtc is { } start && start > from) from = start;
        if (from > to || from >= d.EndAtUtc) yield break;
        DateTimeOffset? at;
        if (d.Kind == TriggerKind.Cron) at = calculator.Next(t, from.AddTicks(-1));
        else if (d.Kind == TriggerKind.FixedRate && (d.StartAtUtc ?? t.NextAtUtc) is { } anchor)
        {
            var interval = TimeSpan.FromSeconds(d.IntervalSeconds).Ticks;
            var offset = ((anchor.UtcTicks - from.UtcTicks) % interval + interval) % interval;
            at = from.AddTicks(offset);
        }
        else throw new SchedulerValidationException("仅 Cron 和固定频率规则支持按计划点补跑。");
        while (at is { } next && next <= to)
        {
            if (TriggerCalculator.Allowed(d, next)) yield return next;
            at = calculator.Next(t, next);
        }
    }

    // 同批严格串行时，前一项在等待重试也必须阻止后续日期。最终失败或取消后继续。
    private bool CanDispatch(ExecutionRecord e)
    {
        // 暂停不影响正在执行的节点，尚未派发的节点和等待重试的节点必须等到恢复。
        if (e.WorkflowId is { } flowId && _flows.GetValueOrDefault(flowId)?.Status == "Paused") return false;
        if (e.BatchId is null || e.BatchLimit < 1) return true;
        if (!_batchMembers.TryGetValue((e.JobId, e.BatchId.Value), out var members)) return true;
        var other = members.Where(id => id != e.Id).Select(id => _active[id]);
        return e.BatchLimit == 1 ? !other.Any(x => x.ScheduledAtUtc < e.ScheduledAtUtc)
            : other.Count(x => x.Status == ExecutionStatus.Running) < e.BatchLimit;
    }

    /// <summary>更新死信处置状态，不覆盖历史尝试和自动关联的最后一次重放。</summary>
    /// <param name="id">原执行。</param><param name="state">待处理、跟进中或已解决。</param>
    /// <param name="note">人工处置说明。</param><param name="version">读取时的版本。</param>
    /// <param name="ct">取消令牌。</param><returns>最新处置记录。</returns>
    public Task<DeadLetterReview> ReviewAsync(Guid id, string state, string note, long version, CancellationToken ct = default)
        => SendAsync<DeadLetterReview>(async s =>
        {
            var row = s.CheckExecution(await s._store.FindExecutionAsync(id, s._stop));
            if (row?.Status != ExecutionStatus.DeadLetter || row.Version != version)
                throw new SchedulerValidationException("死信已更新或已清理，请刷新。");
            if (state is not ("open" or "review" or "resolved") || string.IsNullOrWhiteSpace(note) || note.Length > 500)
                throw new SchedulerValidationException("请选择处置状态并填写 1 至 500 字说明。");
            var review = new DeadLetterReview(state, note.Trim(), s.Now, row.Review?.ReplayId);
            await s.CommitAsync(new(Executions: [row with { Review = review, Version = row.Version + 1 }]));
            return review;
        }, ct);
}
