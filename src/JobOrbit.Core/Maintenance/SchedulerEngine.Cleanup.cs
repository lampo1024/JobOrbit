using Microsoft.Extensions.Logging;

namespace JobOrbit;

/// <summary>后台和手动清理通过相同的调度邮箱按批执行，批次之间让出调度机会。</summary>
public sealed partial class SchedulerEngine
{
    private void ValidatePrune(MaintenanceRequest request)
    {
        if (request.Days is < 1 or > 36500)
            throw new SchedulerValidationException("保留天数必须为 1 至 36500。");
        if (!Enum.IsDefined(request.Category) || request.Archive &&
            request.Category is HistoryCategory.Logs or HistoryCategory.Audit or HistoryCategory.Alerts)
            throw new SchedulerValidationException("分类或归档参数无效。");
        if (request.Category == HistoryCategory.Alerts && _store is not IAlertMaintenance ||
            (request.Archive || request.Category != HistoryCategory.All) && _store is not IHistoryMaintenance)
            throw new SchedulerValidationException("当前存储不支持该清理分类。");
    }

    // 只从调度线程调用，沿用存储的所有权校验和单批事务。零表示只计数。
    private async Task<long> PruneBatchAsync(MaintenanceItem item, int batch)
    {
        try
        {
            return _store is IHistoryMaintenance store
                ? await store.MaintainAsync(item.BeforeUtc, batch, item.Category, item.Archive, _stop)
                : await HistoryStore.PruneAsync(item.BeforeUtc, batch, _stop);
        }
        catch (System.Data.Common.DbException ex) when (!_stop.IsCancellationRequested)
        {
            // 清理事务不更改调度中的任务。可选的清理权限不足时，报告失败而不终止调度循环。
            _log.LogError(ex, "数据维护存储操作失败，分类 {Category}。", item.Category);
            throw new SchedulerValidationException("数据维护失败，请检查存储权限和宿主日志。");
        }
    }

    /// <summary>保留旧版宿主及管理接口的分类预估和清理协议。新面板按签发的预览执行。</summary>
    /// <param name="days">保留天数，至少一天。</param><param name="preview">是否只计数。</param>
    /// <param name="ct">批次间可取消。</param><param name="category">清理范围。</param>
    /// <param name="archive">清理前是否保留归档副本。</param><returns>影响的记录数。</returns>
    public async Task<long> PruneHistoryAsync(int days, bool preview, CancellationToken ct = default,
        HistoryCategory category = HistoryCategory.All, bool archive = false)
    {
        CheckMaintenance(delete: true);
        ValidatePrune(new(category, days, archive));
        var item = new MaintenanceItem(category, days, Now.AddDays(-days), archive, 0);
        if (preview) return await SendAsync<long>(s => new(s.PruneBatchAsync(item, 0)), ct);
        var result = await ExecuteCleanupAsync(null, item, null, ct);
        return result.Items.Single().Count;
    }

    /// <summary>消费当前操作者的预览，使用锁定的截止时间，处理条数不超过预估。</summary>
    /// <param name="previewId">上一步返回的一次性标识。</param>
    /// <param name="ct">批次间取消令牌。</param><returns>实际清理结果。</returns>
    public Task<MaintenanceRun> CleanAsync(Guid previewId, CancellationToken ct = default) =>
        ExecuteCleanupAsync(previewId, null, null, ct);

    // 先在邮箱内占用清理位置，再逐批提交。并发请求不能同时消费同一份预览或重复归档。
    private async Task<MaintenanceRun> ExecuteCleanupAsync(Guid? previewId, MaintenanceItem? legacy, long? automaticVersion, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var automatic = automaticVersion.HasValue;
        var actor = SchedulerAccess.Current?.Actor ?? "system";
        var started = Now;
        var items = await SendAsync<MaintenanceItem[]>(s =>
        {
            CheckMaintenance(delete: true);
            if (s._maintenanceProgress != null) throw new SchedulerValidationException("正在清理数据，请稍后重试。");
            MaintenanceItem[] targets;
            if (automatic)
            {
                if (s._console.MaintenanceVersion != automaticVersion || !s.Retention.Enabled)
                    throw new SchedulerValidationException("自动清理策略已变更。");
                var rules = Rules(s.Retention).Where(x => x.Days > 0).ToArray();
                // 兼容仅实现旧版统一保留接口的第三方宿主，不放宽分类策略的清理范围。
                if (s._store is not IHistoryMaintenance && s._options.Retention.Count == 0)
                    rules = [new(HistoryCategory.All, s._options.HistoryRetentionDays, s._options.ArchiveHistory)];
                foreach (var rule in rules) s.ValidatePrune(rule);
                targets = rules.Select(x => new MaintenanceItem(x.Category, x.Days, started.AddDays(-x.Days), x.Archive, 0)).ToArray();
                s._nextMaintenance = null;
            }
            else if (legacy != null) targets = [legacy];
            else
            {
                if (previewId is not { } id || !s._previews.TryGetValue(id, out var ticket) ||
                    ticket.Actor != actor || ticket.Preview.ExpiresAtUtc <= s.Now)
                    throw new SchedulerValidationException("预览已失效或已使用，请重新预览。");
                s._previews.Remove(id);
                targets = [ticket.Preview.Item];
            }
            if (targets.Length == 0) throw new SchedulerValidationException("请先配置清理分类。");
            s.ReportProgress(new(Guid.NewGuid(), automatic, targets[0].Category, 1, targets.Length,
                0, previewId.HasValue ? targets[0].Count : null, 0, null));
            s.PublishMaintenance();
            return ValueTask.FromResult(targets);
        }, CancellationToken.None);

        var processed = new List<MaintenanceItem>();
        var success = false;
        MaintenanceRun result;
        try
        {
            foreach (var item in items)
            {
                long total = 0;
                processed.Add(item with { Count = 0 });
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var take = previewId.HasValue ? (int)Math.Min(500, item.Count - total) : 500;
                    if (take == 0) break;
                    // 已入邮箱的批次必须等待真实结果，取消或修改策略只影响后续批次。
                    var affected = await SendAsync<long>(async s =>
                    {
                        if (automatic && s._console.MaintenanceVersion != automaticVersion)
                            throw new SchedulerValidationException("自动清理策略已变更，后续批次已停止。");
                        var progress = s._maintenanceProgress!;
                        if (progress.Step != processed.Count)
                        {
                            progress = progress with { Step = processed.Count, Category = item.Category };
                            s.ReportProgress(progress);
                        }
                        // 事务失败时不能把尚未提交的条数显示为已完成。
                        var committed = await s.PruneBatchAsync(item, take);
                        if (committed > 0)
                            s.ReportProgress(progress with
                            {
                                Processed = progress.Processed + committed, Batches = progress.Batches + 1
                            });
                        return committed;
                    }, CancellationToken.None);
                    total += affected;
                    processed[^1] = item with { Count = total };
                    if (affected < take || previewId.HasValue && total == item.Count) break;
                    await Task.Delay(100, ct);
                }
            }
            success = true;
        }
        finally
        {
            result = new MaintenanceRun(started, Now, actor, automatic, success, processed.ToArray());
            await SendAsync<bool>(async s =>
            {
                var final = s._maintenanceProgress!;
                try
                {
                    if (success && processed.FirstOrDefault(x => x.Category == HistoryCategory.Alerts) is { } alerts)
                        s._alerts.ExpireBefore(alerts.BeforeUtc);
                    if (automatic && s._console.MaintenanceVersion == automaticVersion)
                        s._nextMaintenance = s.Now.AddHours(s.Retention.IntervalHours);
                    if (s._store is IConsoleStore)
                    {
                        var runs = s._console.MaintenanceRuns.Insert(0, result);
                        await s.CommitAsync(new StoreChange { Console = s._console with
                        {
                            MaintenanceRuns = runs.Count > 10 ? runs.RemoveAt(10) : runs
                        } });
                    }
                }
                catch
                {
                    // 记录结果失败时也要释放维护位置，避免页面永久停留在执行中。
                    s.ReportProgress(final with { Success = false });
                    throw;
                }
                s.ReportProgress(final with { Success = success });
                // 批量删除会使既有分页窗口失效，只在整轮结束后通知一次，空预览不触发刷新。
                if (processed.Any(x => x.Count > 0))
                {
                    s.InvalidateOverview();
                    s.Changes.Publish((batch, _) => batch.Reset = true);
                }
                s.PublishMaintenance();
                return true;
            }, CancellationToken.None);
        }
        return result;
    }

    /// <summary>等待配置变化或下次执行时间。策略版本绑定整轮，禁用会阻止下一批继续执行。</summary>
    /// <param name="ct">宿主停机令牌。</param><returns>维护服务的生命周期任务。</returns>
    internal async Task RunRetentionAsync(CancellationToken ct)
    {
        // 内部维护线程可以随首装长时间等待，不能像外部命令一样提前返回。
        await _ready.Task.WaitAsync(ct);
        while (!ct.IsCancellationRequested)
        {
            var plan = await SendAsync<(Task Changed, DateTimeOffset? Next, long Version)>(
                s => ValueTask.FromResult((s._reschedule.Task, s._nextMaintenance, s._console.MaintenanceVersion)), ct);
            if (plan.Next == null)
            {
                await plan.Changed.WaitAsync(ct);
                continue;
            }
            var remaining = plan.Next.Value - Now;
            if (remaining > TimeSpan.Zero)
            {
                // 计算相对时长后到计时器注册前，时钟可能已越过计划点。注册后再核对绝对时间，避免多等一轮。
                using var timeout = new CancellationTokenSource(remaining, _clock);
                using var wake = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
                if (Now < plan.Next.Value)
                {
                    try
                    {
                        await plan.Changed.WaitAsync(wake.Token);
                        continue;
                    }
                    catch (OperationCanceledException) when (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
                    {
                        // 仅到期信号允许执行，实际清理仍会核对策略版本。
                    }
                }
            }
            try
            {
                var result = await ExecuteCleanupAsync(null, null, plan.Version, ct);
                _log.LogInformation("自动清理完成，共处理 {Count} 条。", result.Items.Sum(x => x.Count));
            }
            catch (SchedulerValidationException ex) when (!ct.IsCancellationRequested)
            {
                // 避免手动维护恰好占用清理位置时忙等。禁用或更新后沿用新的执行计划。
                _log.LogWarning("本轮自动清理未完成：{Reason}", ex.Message);
                await SendAsync<bool>(s =>
                {
                    if (s._console.MaintenanceVersion == plan.Version && s._nextMaintenance <= s.Now)
                    {
                        s._nextMaintenance = s.Now.AddMinutes(1);
                        s.PublishMaintenance();
                    }
                    return ValueTask.FromResult(true);
                }, ct);
            }
        }
    }
}
