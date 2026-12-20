namespace JobOrbit;

/// <summary>管理页面的策略与运行摘要，不包含历史正文或敏感连接信息。</summary>
public sealed record MaintenanceStatus(long Version, RetentionPolicy Policy, RetentionPolicy Defaults,
    bool Overridden, bool Configurable, bool Classified, bool SupportsAlerts, bool InMemory, bool Running,
    DateTimeOffset? NextAtUtc, IReadOnlyList<MaintenanceRun> Runs)
{
    // 进度只保留在本轮调度宿主内，供新进入页面或断线重连时恢复，不写入控制台文档。
    public MaintenanceProgress? Progress { get; init; }
    /// <summary>只有实现扩展生命周期的内置存储才显示新分类。</summary>
    public bool SupportsTiering { get; init; }
    /// <summary>当前自动归档的等待原因与宿主设定的低峰窗口。</summary>
    public string? DeferredReason { get; init; }
    public string? Window { get; init; }
    public int IdleSeconds { get; init; }
}

/// <summary>由调度器在每批事务提交后推送累计值，允许慢连接跳过中间帧而不丢失计数。</summary>
/// <param name="RunId">本轮关联标识，独立于能执行删除的预览凭证。</param>
/// <param name="Automatic">是否为自动计划。</param>
/// <param name="Category">当前清理分类。</param>
/// <param name="Step">从一开始的当前分类序号。</param>
/// <param name="Steps">本轮计划的分类数。</param>
/// <param name="Processed">所有分类已提交的处理量。</param>
/// <param name="Expected">预览锁定的数量上限，后台计划不额外扫描数据库。</param>
/// <param name="Batches">已有数据变更的已提交批次数。</param>
/// <param name="Success">执行中为空，结束时指示整轮是否成功。</param>
public sealed record MaintenanceProgress(Guid RunId, bool Automatic, HistoryCategory Category, int Step,
    int Steps, long Processed, long? Expected, int Batches, bool? Success);

/// <summary>按独立版本保存保留策略。显式恢复才会移除宿主配置的覆盖。</summary>
public sealed record MaintenanceCommand(long Version, RetentionPolicy? Policy = null, bool Reset = false);

/// <summary>单次手动清理的选择，与下次自动执行使用的参数隔离。</summary>
public sealed record MaintenanceRequest(HistoryCategory Category, int Days, bool Archive = false);

/// <summary>预览由调度器签发，执行时只接受预览标识，防止时间边界和选项漂移。</summary>
public sealed record MaintenancePreview(Guid Id, DateTimeOffset ExpiresAtUtc, MaintenanceItem Item);

/// <summary>管理数据保留策略和预览，复用调度器单写者与控制台事务，和任务参数版本互不影响。</summary>
public sealed partial class SchedulerEngine
{
    private readonly TimeZoneInfo _maintenanceZone;
    private DateTimeOffset _lastWorkAt;
    private string? _deferredReason;
    private readonly RetentionPolicy _maintenanceDefaults;

    // 低峰窗口只是附加限制。即使处于凌晨，只要有任务要处理就不启动新批次。
    private string? MaintenanceBlock()
    {
        var now = Now;
        if (_options.MaintenanceWindowStart is { } start && _options.MaintenanceWindowEnd is { } end &&
            !TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, _maintenanceZone).DateTime).IsBetween(start, end))
            return "等待进入低峰时间窗";
        if (_closing || _running.Count > 0 || _pendingNodes.Count > 0 || _mailbox.Reader.Count > _options.CommandCapacity / 2)
            return "等待运行任务和就绪队列清空";
        if (now - _lastWorkAt < TimeSpan.FromSeconds(_options.MaintenanceIdleSeconds))
            return "等待调度器持续空闲";
        // 查询时间堆顶，避免每轮遍历任务和预约。为已计划的派发至少保留一秒提前量。
        var soon = now.AddSeconds(1);
        if (_eventWake <= soon || TryPeek(out _, out var due) && due <= soon)
            return "即将有任务到期，优先处理调度";
        return null;
    }

    // 空闲检查未通过时不访问维护表、不写历史。在下次检查时间或原因变化时推送，避免制造新的维护日志。
    private bool CanStartMaintenance(long version)
    {
        if (version != _console.MaintenanceVersion || !Retention.Enabled) return false;
        var reason = MaintenanceBlock();
        var changed = _deferredReason != reason;
        _deferredReason = reason;
        if (reason != null) _nextMaintenance = Now.AddMinutes(1);
        if (changed || reason != null) PublishMaintenance();
        return reason == null;
    }
    private RetentionPolicy Retention => _console.Maintenance ?? _maintenanceDefaults;
    private readonly Dictionary<Guid, (string Actor, MaintenancePreview Preview)> _previews = [];
    private MaintenanceProgress? _maintenanceProgress;
    private DateTimeOffset? _nextMaintenance;
    private TaskCompletionSource _reschedule = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // 沿用宿主原有分类优先级。只为执行明细继承全局天数，日志、审计和消息须单独启用。
    private static RetentionPolicy HostRetention(SchedulerOptions options)
    {
        int Days(HistoryCategory category)
        {
            if (options.Retention.TryGetValue(category, out var days)) return days;
            if (options.HistoryRetentionDays > 0 && category is >= HistoryCategory.Success and <= HistoryCategory.Other)
                return options.HistoryRetentionDays;
            if (!options.AutomaticTiering) return 0;
            // 自动分层只移动终态执行，不默认删除审计、工作流和事件去重凭据。
            return category switch
            {
                HistoryCategory.Success or HistoryCategory.Other => 7,
                HistoryCategory.Failure or HistoryCategory.DeadLetter => 30,
                HistoryCategory.ArchiveCopies or HistoryCategory.OperationLogs => 90,
                _ => 0
            };
        }
        var policy = new RetentionPolicy
        {
            Enabled = false, Archive = options.AutomaticTiering || options.ArchiveHistory, IntervalHours = options.MaintenanceIntervalHours,
            Success = Days(HistoryCategory.Success), Failure = Days(HistoryCategory.Failure),
            DeadLetter = Days(HistoryCategory.DeadLetter), Other = Days(HistoryCategory.Other),
            Logs = Days(HistoryCategory.Logs), Audit = Days(HistoryCategory.Audit), Alerts = Days(HistoryCategory.Alerts),
            ArchiveCopies = Days(HistoryCategory.ArchiveCopies), EventReceipts = Days(HistoryCategory.EventReceipts),
            WorkflowRuns = Days(HistoryCategory.WorkflowRuns), OperationLogs = Days(HistoryCategory.OperationLogs),
            SpaceSamples = Days(HistoryCategory.SpaceSamples)
        };
        return policy with { Enabled = Rules(policy).Any(r => r.Days > 0) };
    }

    // 先归档或清理执行，再处理留下的执行日志，避免同一条执行被重复计算或归档前丢日志。
    private static MaintenanceRequest[] Rules(RetentionPolicy p) =>
    [
        new(HistoryCategory.Success, p.Success, p.Archive), new(HistoryCategory.Failure, p.Failure, p.Archive),
        new(HistoryCategory.DeadLetter, p.DeadLetter, p.Archive), new(HistoryCategory.Other, p.Other, p.Archive),
        new(HistoryCategory.Logs, p.Logs), new(HistoryCategory.Audit, p.Audit), new(HistoryCategory.Alerts, p.Alerts),
        new(HistoryCategory.ArchiveCopies, p.ArchiveCopies), new(HistoryCategory.EventReceipts, p.EventReceipts),
        new(HistoryCategory.WorkflowRuns, p.WorkflowRuns), new(HistoryCategory.OperationLogs, p.OperationLogs),
        new(HistoryCategory.SpaceSamples, p.SpaceSamples)
    ];

    private static bool CanViewMaintenance(SchedulerAccess a) =>
        a.Global && (a.Allows("admin") || a.Allows("audit") || a.Allows("delete"));

    // 界面的可见性不能代替后端授权，手动与自动清理均要求全局删除权限。
    private static void CheckMaintenance(bool delete = false, bool configure = false)
    {
        if (SchedulerAccess.Current is { } a && (!CanViewMaintenance(a) || delete && !a.Allows("delete") ||
            configure && !a.Allows("admin"))) throw new SchedulerAccessDeniedException();
    }

    private bool SupportsTiering => _store is MemorySchedulerStore or IIsolatedMaintenance;

    private MaintenanceStatus MaintenanceView() => new(_console.MaintenanceVersion, Retention, _maintenanceDefaults,
        _console.Maintenance != null, _store is IHistoryMaintenance and IConsoleStore, _store is IHistoryMaintenance,
        _store is IAlertMaintenance, _store is MemorySchedulerStore, _maintenanceProgress != null,
        _nextMaintenance, _console.MaintenanceRuns) {
            Progress = _maintenanceProgress, SupportsTiering = SupportsTiering, DeferredReason = _deferredReason,
            IdleSeconds = _options.MaintenanceIdleSeconds,
            Window = _options.MaintenanceWindowStart is { } start && _options.MaintenanceWindowEnd is { } end
                ? $"{start:HH:mm:ss} – {end:HH:mm:ss} · {_maintenanceZone.Id}" : null
        };

    // 进度和保留策略权限相同。单独推送小消息，避免每批重复发送策略和十次历史记录。
    private void ReportProgress(MaintenanceProgress value)
    {
        _maintenanceProgress = value.Success.HasValue ? null : value;
        Changes.Publish((batch, access) =>
        {
            if (CanViewMaintenance(access)) batch.MaintenanceProgress = value;
        });
    }

    private void PublishMaintenance()
    {
        var view = MaintenanceView();
        Changes.Publish((batch, access) =>
        {
            if (CanViewMaintenance(access)) batch.Maintenance = view;
        });
    }

    // 等待策略变化或下一次运行，禁用期间不设置定时器，也不查询数据库。
    private void ScheduleMaintenance()
    {
        _deferredReason = null;
        _nextMaintenance = Retention.Enabled ? Now.AddMinutes(1) : null;
        var old = _reschedule;
        _reschedule = new(TaskCreationOptions.RunContinuationsAsynchronously);
        old.TrySetResult();
    }

    /// <summary>读取生效策略、下次执行时间和最近十次清理结果。</summary>
    /// <param name="ct">取消等待令牌。</param><returns>当前宿主的维护状态。</returns>
    public Task<MaintenanceStatus> MaintenanceAsync(CancellationToken ct = default) =>
        SendAsync<MaintenanceStatus>(s =>
        {
            CheckMaintenance();
            return ValueTask.FromResult(s.MaintenanceView());
        }, ct);

    /// <summary>保存或重置保留策略，提交后通知后台任务重新计时。</summary>
    /// <param name="command">编辑时的策略版本和完整新值或重置指令。</param>
    /// <param name="ct">取消等待令牌。</param><returns>提交后的状态。</returns>
    public Task<MaintenanceStatus> ChangeMaintenanceAsync(MaintenanceCommand command, CancellationToken ct = default) =>
        SendAsync<MaintenanceStatus>(async s =>
        {
            CheckMaintenance(delete: true, configure: true);
            if (s._store is not IConsoleStore || s._store is not IHistoryMaintenance)
                throw new SchedulerValidationException("当前存储不支持在线保存清理策略。");
            if (command.Version != s._console.MaintenanceVersion)
                throw new SchedulerValidationException("清理策略已更新，请载入最新值后再试。");
            if (command.Reset != (command.Policy == null))
                throw new SchedulerValidationException("请提交完整的清理策略或选择恢复默认。");
            var policy = command.Policy ?? s._maintenanceDefaults;
            var rules = Rules(policy);
            if (policy.IntervalHours is < 1 or > 168 || rules.Any(x => x.Days is < 0 or > 36500) ||
                policy.Enabled && !rules.Any(x => x.Days > 0))
                throw new SchedulerValidationException("间隔应为 1 至 168 小时，保留天数应为 0 至 36500。启用时至少设置一个正数天数。");
            if (!s.SupportsTiering && rules.Any(x => x.Category >= HistoryCategory.ArchiveCopies && x.Days > 0))
                throw new SchedulerValidationException("当前存储不支持扩展保留策略。");
            if (policy.Alerts > 0 && s._store is not IAlertMaintenance)
                throw new SchedulerValidationException("当前存储不支持告警清理。");
            await s.CommitAsync(new StoreChange { Console = s._console with
            {
                MaintenanceVersion = command.Version + 1, Maintenance = command.Policy
            } });
            s._previews.Clear();
            s.ScheduleMaintenance();
            s.PublishMaintenance();
            return s.MaintenanceView();
        }, ct);

    /// <summary>以服务端当前时间锁定手动清理截止点，预览不会移除数据。</summary>
    /// <param name="request">单个数据分类、保留天数及归档选项。</param>
    /// <param name="ct">取消等待令牌。</param><returns>十分钟内仅本人可使用一次的清理预览。</returns>
    public async Task<MaintenancePreview> PreviewMaintenanceAsync(MaintenanceRequest request, CancellationToken ct = default)
    {
        CheckMaintenance(delete: true);
        if (request.Category == HistoryCategory.All)
            throw new SchedulerValidationException("请选择具体分类，未解决的死信不能清理。");
        ValidatePrune(request);
        var item = new MaintenanceItem(request.Category, request.Days, Now.AddDays(-request.Days), request.Archive, 0);
        var count = await PreviewCountAsync(item, ct);
        return await SendAsync<MaintenancePreview>(s =>
        {
            CheckMaintenance(delete: true);
            var now = s.Now;
            var result = new MaintenancePreview(Guid.NewGuid(), now.AddMinutes(10), item with { Count = count });
            // 仅非空预览需要占用内存，过期或超过容量的凭据须重新预览。
            if (count > 0)
            {
                foreach (var key in s._previews.Where(x => x.Value.Preview.ExpiresAtUtc <= now).Select(x => x.Key).ToArray())
                    s._previews.Remove(key);
                if (s._previews.Count >= 128) s._previews.Remove(s._previews.MinBy(x => x.Value.Preview.ExpiresAtUtc).Key);
                s._previews[result.Id] = (SchedulerAccess.Current?.Actor ?? "system", result);
            }
            return ValueTask.FromResult(result);
        }, ct);
    }
}
