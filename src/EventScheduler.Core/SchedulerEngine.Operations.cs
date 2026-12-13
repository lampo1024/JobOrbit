namespace EventScheduler;

/// <summary>提交独立的临时执行，重放和按业务日期补跑复用原调度队列与幂等机制。</summary>
public sealed record RunPlan(Guid RequestId, string? PayloadJson = null, Guid? ReplayId = null,
    DateOnly? FromDate = null, DateOnly? ToDate = null, string TimeZoneId = "Asia/Shanghai", SlotRange? Range = null, int BatchLimit = 0);

/// <summary>管理端运维命令。除只读历史查询外，所有状态变更均经过调度器邮箱串行提交。</summary>
public sealed partial class SchedulerEngine
{
    private IExecutionHistoryStore HistoryStore => _store as IExecutionHistoryStore
        ?? throw new SchedulerValidationException("当前存储未提供分页和清理能力。");

    // 已清理的执行仍然参与去重，旧存储保留原来的查询方式。
    private async Task<Guid?> ResolveAsync(string key) => _store is IExecutionHistoryStore store
        ? await store.ResolveAsync(key, _stop) : (await _store.FindByFireKeyAsync(key, _stop))?.Id;

    /// <summary>使用独立查询通道，不在调度器主循环内执行历史计数。</summary>
    /// <param name="query">筛选及分页条件。</param><param name="ct">调用方取消令牌。</param>
    /// <returns>筛选后的总数和当前页。</returns>
    public async Task<ExecutionPage> QueryHistoryAsync(ExecutionQuery query, CancellationToken ct = default)
    {
        query = query.Normalize() with { AllowedGroups = null, AllowedJobs = null };
        if (query.IsBacklog) return await WaitingPageAsync(query, ct);
        var scoped = await HistoryScopeAsync(query, ct);
        if (scoped.IsRanking) return await RankingPageAsync(scoped, ct);
        return await HistoryStore.QueryAsync(scoped, ct);
    }

    /// <summary>导出当前筛选的全部记录，沿用历史与概览下钻的排序及可见范围。</summary>
    /// <param name="query">忽略当前页码和每页条数。</param><param name="ct">取消令牌。</param>
    /// <returns>仅保留可导出的执行摘要，超过上限时整批拒绝，避免误以为导出完整。</returns>
    public async Task<ExecutionSummary[]> ExportHistoryAsync(ExecutionQuery query, CancellationToken ct = default)
    {
        var result = await QueryHistoryAsync(query with
        {
            Page = 1, PageSize = ExecutionQuery.ExportLimit, ExportSummary = true, WindowOffset = null
        }, ct);
        if (result.Total > ExecutionQuery.ExportLimit)
            throw new SchedulerValidationException($"共 {result.Total} 条，单次最多导出 {ExecutionQuery.ExportLimit} 条，请缩小筛选范围。");
        if (result.Total != result.Items.Count)
            throw new SchedulerValidationException("导出期间记录发生变化，请刷新后重试。");
        // 即使存储实现返回了完整对象，也只按字段白名单生成导出数据。
        if (SchedulerAccess.Current is { Global: false })
        {
            var visible = (await ListJobsAsync(ct)).Select(j => j.Id).ToHashSet();
            if (result.Items.Any(e => !visible.Contains(e.JobId))) throw new SchedulerAccessDeniedException();
        }
        return result.Items.Select(e => new ExecutionSummary(e.Id, e.JobId, e.Snapshot.Key, e.TriggerId,
            e.Status.ToString(), e.Attempt, e.CreatedAtUtc, e.ScheduledAtUtc, e.StartedAtUtc, e.CompletedAtUtc, e.DurationMs)).ToArray();
    }

    // 历史和任务量同时检查当前任务归属与执行快照分组，避免跨组迁移后泄露旧记录。
    private async Task<ExecutionQuery> HistoryScopeAsync(ExecutionQuery query, CancellationToken ct)
    {
        var access = SchedulerAccess.Current;
        var ids = access is { Global: false } ? (await ListJobsAsync(ct)).Select(j => j.Id).ToArray() : null;
        return query with { AllowedJobs = ids, AllowedGroups = ids is null ? null : access!.Groups };
    }

    /// <summary>清理指定保留天数之前完成的执行，按批提交以让出调度机会。</summary>
    /// <param name="days">保留天数，至少一天。</param><param name="preview">是否仅返回预估条数。</param>
    /// <param name="ct">批次间可取消。</param><returns>受影响的记录数。</returns>
    /// <param name="category">只处理所选分类。</param><param name="archive">清理前在本库保留归档副本。</param>
    public async Task<long> PruneHistoryAsync(int days, bool preview, CancellationToken ct = default, HistoryCategory category = HistoryCategory.All, bool archive = false)
    {
        if (days is < 1 or > 36500) throw new SchedulerValidationException("历史保留天数必须为 1 至 36500。");
        if (!Enum.IsDefined(category) || archive && category is HistoryCategory.Logs or HistoryCategory.Audit)
            throw new SchedulerValidationException("分类或归档参数无效。");
        if ((archive || category != HistoryCategory.All) && _store is not IHistoryMaintenance)
            throw new SchedulerValidationException("当前存储未实现分类保留。");
        var before = Now.AddDays(-days);
        long count = 0;
        while (true)
        {
            var n = await SendAsync<long>(async s => s._store is IHistoryMaintenance maintenance
                ? await maintenance.MaintainAsync(before, preview ? 0 : 500, category, archive, s._stop)
                : await s.HistoryStore.PruneAsync(before, preview ? 0 : 500, s._stop), ct);
            // 清理直接走历史存储，不经过常规提交。预估数量不会产生数据变化。
            if (!preview && n > 0)
            {
                InvalidateOverview();
                Changes.Publish((batch, _) => batch.Reset = true);
            }
            count += n;
            if (preview || n < 500) return count;
            await Task.Delay(100, ct);
        }
    }

    /// <summary>临时执行、按历史快照重放或按日期补跑，不更改原任务及其触发计划。</summary>
    /// <param name="jobId">启用中的目标任务。</param><param name="plan">稳定请求标识、可选临时参数与补跑范围。</param>
    /// <param name="ct">取消等待令牌。</param><returns>按日期排列的执行标识，重投返回已有标识。</returns>
    public Task<Guid[]> RunPlanAsync(Guid jobId, RunPlan plan, CancellationToken ct = default)
        => SendAsync<Guid[]>(async s =>
        {
            if (plan.RequestId == Guid.Empty) throw new SchedulerValidationException("需要有效请求标识。");
            if (plan.BatchLimit is < 0 or > 100) throw new SchedulerValidationException("批次并发应为 0 至 100。");
            s.GetJob(jobId);
            if (plan.Range is null && plan.ReplayId is null && plan.FromDate is null && plan.ToDate is null &&
                await s.ResolveAsync($"manual:{jobId:N}:{plan.RequestId:N}") is { } accepted) return [accepted];
            var job = s.ExistingJob(jobId);
            if (job.Status != JobStatus.Active) throw new SchedulerValidationException("该任务未启用。");
            var slots = new List<(DateTimeOffset At, string Key)>();
            ExecutionRecord? deadLetter = null;
            if (plan.Range is { } range)
            {
                if (plan.ReplayId != null || plan.FromDate != null || plan.ToDate != null)
                    throw new SchedulerValidationException("规则补跑不能与其他模式同时提交。");
                foreach (var at in s.BackfillSlots(jobId, range))
                    slots.Add((at, $"backfill:{range.TriggerId:N}:{at.UtcTicks}:{plan.RequestId:N}"));
            }
            else if (plan.ReplayId is { } replay)
            {
                if (plan.FromDate.HasValue || plan.ToDate.HasValue)
                    throw new SchedulerValidationException("历史重放不能同时指定日期范围。");
                var source = s.CheckExecution(await s._store.FindExecutionAsync(replay, s._stop));
                if (source is null || source.JobId != jobId || !source.IsTerminal)
                    throw new SchedulerValidationException("请从该任务的已结束记录发起重放。");
                if (source.Status == ExecutionStatus.DeadLetter) deadLetter = source;
                // 重放原始模板，不能将展示用的星号占位符发送给业务服务。
                var payload = plan.PayloadJson ?? s._httpPayload?.Read(source) ?? source.Snapshot.PayloadJson;
                job = job with { Definition = source.Snapshot with { PayloadJson = payload } };
                slots.Add((source.ScheduledAtUtc, $"replay:{replay:N}:{plan.RequestId:N}"));
            }
            else if (plan.FromDate.HasValue || plan.ToDate.HasValue)
            {
                if (plan.FromDate is not { } from || plan.ToDate is not { } to || from.Year < 2000 ||
                    to.Year > 9980 || to < from || to.DayNumber - from.DayNumber >= 31)
                    throw new SchedulerValidationException("请指定 1 至 31 个连续业务日期。");
                if (string.IsNullOrWhiteSpace(plan.TimeZoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(plan.TimeZoneId, out var zone))
                    throw new SchedulerValidationException("补跑时区无效。");
                if (to > DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.Now, zone).DateTime))
                    throw new SchedulerValidationException("不能补跑未来的业务日期。");
                if (to != from && job.Definition.Concurrency is ConcurrencyPolicy.SkipIfRunning or ConcurrencyPolicy.ReplaceRunning)
                    throw new SchedulerValidationException("跳过或替换策略请逐日补跑，避免丢失日期。");
                for (var date = from; date <= to; date = date.AddDays(1))
                {
                    var local = date.ToDateTime(TimeOnly.MinValue);
                    if (zone.IsInvalidTime(local)) throw new SchedulerValidationException("所选时区存在无效的午夜时刻。");
                    slots.Add((TimeZoneInfo.ConvertTimeToUtc(local, zone), $"backfill:{jobId:N}:{date.DayNumber}:{plan.RequestId:N}"));
                }
            }
            else slots.Add((s.Now, $"manual:{jobId:N}:{plan.RequestId:N}"));

            if (slots.Count > 1 && job.Definition.Concurrency is ConcurrencyPolicy.SkipIfRunning or ConcurrencyPolicy.ReplaceRunning)
                throw new SchedulerValidationException("跳过或替换策略仅支持单个时间点。");
            if (plan.PayloadJson is not null) job = job with { Definition = job.Definition with { PayloadJson = plan.PayloadJson } };
            s.ValidateJob(job.Definition);
            var ids = new List<Guid>();
            var pending = new List<ExecutionRecord>();
            foreach (var slot in slots)
            {
                if (await s.ResolveAsync(slot.Key) is { } id) { ids.Add(id); continue; }
                if (s.SkipBusy(job, pending.Count)) throw new SchedulerValidationException("当前任务已有未完成的执行，请稍后重试。");
                if (s.IsFull(pending.Count) && !s._limits.SkipOnOverflow)
                    throw new SchedulerValidationException("队列已满，批次未提交。");
                var record = s.NewExecution(job, plan.Range?.TriggerId, slot.Key, slot.At, reserved: pending.Count);
                if (plan.Range != null || plan.FromDate.HasValue)
                    record = record with { BatchId = plan.RequestId, BatchLimit = plan.BatchLimit, BatchSize = slots.Count };
                pending.Add(record);
                ids.Add(record.Id);
            }
            if (pending.Count > 0)
            {
                // 重放关联与新执行同时提交，避免留下无法追踪的死信处置记录。
                if (deadLetter is { } row)
                    pending.Add(row with
                    {
                        Version = row.Version + 1,
                        Review = new("review", row.Review?.Note ?? "已提交重放", s.Now, ids[0])
                    });
                await s.CommitAsync(new(Executions: pending));
                if (pending.Any(e => !e.IsTerminal)) await s.RequestReplacementAsync(jobId);
            }
            return ids.ToArray();
        }, ct);

    /// <summary>在一个事务内变更多个任务的状态，避免失效任务造成部分提交。</summary>
    /// <param name="ids">待处理任务标识。</param><param name="status">目标状态。</param>
    /// <param name="ct">取消等待令牌。</param><returns>实际变更数。</returns>
    public Task<int> SetJobStatusesAsync(Guid[] ids, JobStatus status, CancellationToken ct = default)
        => SendAsync<int>(async s =>
        {
            if (ids is not { Length: > 0 and <= 100 } || !Enum.IsDefined(status))
                throw new SchedulerValidationException("每批请选择 1 至 100 个任务和有效状态。");
            var changed = ids.Distinct().Select(s.ExistingJob).Where(j => j.Status != status)
                .Select(j => j with { Version = j.Version + 1, Status = status, PauseReason = null, UpdatedAtUtc = s.Now }).ToArray();
            if (changed.Length != 0) await s.CommitAsync(new(Jobs: changed));
            return changed.Length;
        }, ct);
}
