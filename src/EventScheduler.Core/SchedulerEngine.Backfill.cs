namespace EventScheduler;

/// <summary>规则补跑预览。版本参与提交校验，防止确认时使用已修改的规则。</summary>
public sealed record SlotRange(Guid TriggerId, DateTimeOffset FromUtc, DateTimeOffset ToUtc, long Version);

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

    /// <summary>查看闭区间内的计划点，无写入或触发副作用。</summary>
    /// <param name="jobId">所属任务。</param><param name="range">规则及起止时刻。</param>
    /// <param name="ct">取消令牌。</param><returns>按时间升序排列的计划点。</returns>
    public Task<DateTimeOffset[]> PreviewBackfillAsync(Guid jobId, SlotRange range, CancellationToken ct = default)
        => SendAsync<DateTimeOffset[]>(s => ValueTask.FromResult(s.BackfillSlots(jobId, range)), ct);

    private DateTimeOffset[] BackfillSlots(Guid jobId, SlotRange range)
    {
        GetJob(jobId);
        var t = GetTrigger(range.TriggerId);
        var d = t.Definition;
        if (t.JobId != jobId || t.Status == TriggerStatus.Deleted || t.Generation != range.Version)
            throw new SchedulerValidationException("规则已变更或不属于此任务，请重新选择。");
        var from = range.FromUtc.ToUniversalTime();
        var to = range.ToUtc.ToUniversalTime();
        if (from.Year < 2000 || from > to || to > Now || to - from > TimeSpan.FromDays(31))
            throw new SchedulerValidationException("时间段最长 31 天，结束时间不能晚于当前时间。");
        if (d.StartAtUtc is { } start && start > from) from = start;
        DateTimeOffset? at;
        if (d.Kind == TriggerKind.Cron) at = _calculator.Next(t, from.AddTicks(-1));
        else if (d.Kind == TriggerKind.FixedRate && (d.StartAtUtc ?? t.NextAtUtc) is { } anchor)
        {
            var interval = TimeSpan.FromSeconds(d.IntervalSeconds).Ticks;
            var offset = ((anchor.UtcTicks - from.UtcTicks) % interval + interval) % interval;
            at = from.AddTicks(offset);
        }
        else throw new SchedulerValidationException("仅 Cron 和固定频率规则支持按计划点补跑。");
        var slots = new List<DateTimeOffset>();
        while (at is { } next && next <= to)
        {
            if (!TriggerCalculator.Allowed(d, next)) { at = _calculator.Next(t, next); continue; }
            if (slots.Count == 100) throw new SchedulerValidationException("计划点超过 100 个，请缩小时间范围。");
            slots.Add(next);
            at = _calculator.Next(t, next);
        }
        if (slots.Count == 0) throw new SchedulerValidationException("该时间段内没有符合规则的计划点。");
        return slots.ToArray();
    }

    // 同批严格串行时，前一项在等待重试也必须阻止后续日期。最终失败或取消后继续。
    private bool CanDispatch(ExecutionRecord e)
    {
        // 暂停不影响正在执行的节点，尚未派发的节点和等待重试的节点必须等到恢复。
        if (e.WorkflowId is { } flowId && _flows.GetValueOrDefault(flowId)?.Status == "Paused") return false;
        if (e.BatchId is null || e.BatchLimit < 1) return true;
        var other = _active.Values.Where(x => x.JobId == e.JobId && x.BatchId == e.BatchId && x.Id != e.Id);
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
