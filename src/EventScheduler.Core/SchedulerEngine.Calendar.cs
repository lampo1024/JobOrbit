namespace EventScheduler;

/// <summary>调度日历中的预计时间。固定延迟需要实际完成时间，仅显示已确定的下一次。</summary>
public sealed record PlannedFire(Guid TriggerId, Guid JobId, string Name, DateTimeOffset AtUtc, bool Conflict);
/// <summary>限制返回量，并明确告知调用端预览是否截断。</summary>
public sealed record SchedulePlan(PlannedFire[] Items, bool Truncated);
/// <summary>用于编辑器的规则冲突检查，排除正在编辑的旧版本。</summary>
public sealed record ConflictQuery(Guid JobId, Guid? TriggerId, TriggerDefinition Definition);

/// <summary>预览只对规则副本进行计算，定时恢复复用时间队列，避免扫描暂停规则。</summary>
public sealed partial class SchedulerEngine
{
    /// <summary>暂停至给定时刻。提前人工恢复会使原队列项失效。</summary>
    /// <param name="id">规则标识。</param><param name="until">到期时间。</param><param name="ct">取消令牌。</param><returns>更新的规则。</returns>
    public Task<TriggerRecord> SuspendUntilAsync(Guid id, DateTimeOffset until, CancellationToken ct = default)
        => SendAsync<TriggerRecord>(async s =>
        {
            var t = s.GetTrigger(id);
            s.ExistingJob(t.JobId);
            if (t.Status != TriggerStatus.Active || until <= s.Now || until.Year > 9980)
                throw new SchedulerValidationException("请选择启用中的规则和未来恢复时间。");
            var paused = t with { Status = TriggerStatus.Paused, ResumeAtUtc = until.ToUniversalTime(), Version = t.Version + 1 };
            await s.CommitAsync(new(Triggers: [paused]));
            return paused;
        }, ct);

    /// <summary>汇总未来计划或只校验当前草稿。最多取每条规则 500 次并标示截断。</summary>
    /// <param name="from">包含下界。</param><param name="to">排除上界。</param><param name="jobId">可选任务范围。</param>
    /// <param name="draft">待检查的规则。</param><param name="ct">取消令牌。</param><returns>有序计划与冲突标记。</returns>
    public async Task<SchedulePlan> CalendarAsync(DateTimeOffset from, DateTimeOffset to, Guid? jobId, ConflictQuery? draft, CancellationToken ct)
    {
        if (from >= to || to - from > TimeSpan.FromDays(32) || from.Year < 2000 || to.Year > 9980)
            throw new SchedulerValidationException("请选择最多 31 个日历日。");
        var rules = await SendAsync<TriggerRecord[]>(s =>
        {
            var list = s._triggers.Values.Where(t => Visible(s._jobs[t.JobId]) && s.Eligible(t) && t.NextAtUtc != null &&
                (jobId == null || t.JobId == jobId) && t.Id != draft?.TriggerId).ToList();
            if (draft != null)
            {
                var job = s.ExistingJob(draft.JobId);
                var preview = s.NewTrigger(job.Id, job.Definition.Key, draft.Definition);
                s._calculator.Forget(preview.Id);
                list.Add(preview);
            }
            return ValueTask.FromResult(list.ToArray());
        }, ct);
        var calculator = new TriggerCalculator([]);
        var times = new List<PlannedFire>();
        bool truncated = false;
        foreach (var t in rules)
        {
            ct.ThrowIfCancellationRequested();
            if (times.Count >= 5000) { truncated = true; break; }
            var d = t.Definition;
            var at = t.NextAtUtc;
            if (at < from && d.Kind == TriggerKind.Cron) at = calculator.Next(t, from.AddTicks(-1));
            if (at < from && d.Kind == TriggerKind.FixedRate && at is { } a)
            {
                var ticks = TimeSpan.FromSeconds(d.IntervalSeconds).Ticks;
                var diff = (from - a).Ticks;
                at = a.AddTicks((diff + ticks - 1) / ticks * ticks);
                if (!TriggerCalculator.Allowed(d, at.Value)) at = calculator.Next(t, at.Value);
            }
            var remaining = d.MaxFires > 0 ? d.MaxFires - t.Fired : int.MaxValue;
            for (int n = 0; at is { } value && value >= from && value < to && n < remaining; n++)
            {
                if (n >= 500 || times.Count >= 5000) { truncated = true; break; }
                times.Add(new(t.Id, t.JobId, d.Name ?? d.Cron ?? d.Kind.ToString(), value, false));
                if (d.Kind is not (TriggerKind.Cron or TriggerKind.FixedRate)) break;
                at = calculator.Next(t, value);
            }
        }
        var items = times.GroupBy(x => (x.JobId, x.AtUtc)).SelectMany(group =>
            group.Select(item => item with { Conflict = group.Count() > 1 })).OrderBy(x => x.AtUtc).ToArray();
        return new(items, truncated);
    }
}
