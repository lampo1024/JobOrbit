namespace JobOrbit;

/// <summary>业务预约沿用调度器的单写者、授权、调度快照和版本提交，避免先取消再创建产生空窗。</summary>
public sealed partial class SchedulerEngine
{
    /// <inheritdoc/>
    public Task<Guid> ScheduleBusinessAsync<TJob>(BusinessReference business, DateTimeOffset dueAt,
        object? payload, Guid requestId, string? jobKey = null, CancellationToken ct = default)
        where TJob : class, IScheduledJob
    {
        if (business == null || string.IsNullOrWhiteSpace(business.Kind) || business.Kind.Length > 32 ||
            business.Kind.Any(char.IsControl) || string.IsNullOrWhiteSpace(business.Key) ||
            business.Key.Length > 64 || business.Key.Any(char.IsControl))
            throw new SchedulerValidationException("业务类型与业务标识不能为空，长度分别不超过 32 和 64。");
        return ReserveAsync<TJob>(null, dueAt.ToUniversalTime(), payload, requestId, jobKey, ct, business);
    }

    /// <summary>发件箱回执丢失且订单已经支付时，只读查询原预约，避免为撤销检查反而创建新任务。</summary>
    /// <param name="jobKey">目标任务键。</param><param name="requestId">原投递标识。</param>
    /// <param name="ct">单条核对超时。</param><returns>原执行标识，尚未受理时为空。</returns>
    internal Task<Guid?> ResolveBusinessAsync(string jobKey, Guid requestId, CancellationToken ct)
        => SendAsync<Guid?>(async s =>
        {
            if (!s._jobKeys.TryGetValue(jobKey, out var id)) return null;
            s.GetJob(id);
            return await s.ResolveAsync($"scheduled:{id:N}:{requestId:N}");
        }, ct);

    /// <inheritdoc/>
    public Task<ReservationReceipt> ChangeReservationAsync(Guid executionId, ReservationCommand command,
        CancellationToken ct = default) => SendAsync<ReservationReceipt>(async s =>
    {
        if (SchedulerAccess.Current?.Allows("execute") == false) throw new SchedulerAccessDeniedException();
        if (command == null || command.CommandId == Guid.Empty || command.Version < 1 ||
            string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Length > 160 || command.Reason.Any(char.IsControl))
            throw new SchedulerValidationException("请提供命令标识、预约版本和 160 字以内的变更原因。");
        var row = s.CheckExecution(await s._store.FindExecutionAsync(executionId, s._stop))
            ?? throw new SchedulerValidationException("预约记录不存在。");
        if (SchedulerAccess.Current is { Global: false } && s._jobs[row.JobId].HttpReservationsOnly)
            throw new SchedulerAccessDeniedException();
        var due = command.DueAtUtc?.ToUniversalTime();
        var reason = ExecutionRedaction.Text(command.Reason.Trim());
        var prior = row.ReservationChanges.FirstOrDefault(x => x.CommandId == command.CommandId);
        if (prior != null)
        {
            if (prior.DueAtUtc != due || prior.Version != command.Version + 1 || prior.Reason != reason)
                throw new SchedulerValidationException("该命令标识已用于其他变更。");
            return prior;
        }
        if (row.Status != ExecutionStatus.Delayed || row.Version != command.Version)
            throw new SchedulerValidationException($"预约已变化，当前版本 {row.Version}，状态 {row.Status}，请刷新后确认。");
        if (due.HasValue && (due <= s.Now || due.Value.Year > 9980))
            throw new SchedulerValidationException("新计划时间必须晚于当前时间。");
        // 为撤销预留一次变更空间，避免频繁改期导致快照无限增长。
        if (due != null && row.ReservationChanges.Count >= 32)
            throw new SchedulerValidationException("单笔预约最多改期 32 次。");
        var receipt = new ReservationReceipt(command.CommandId, row.Version + 1, row.ScheduledAtUtc, due,
            reason, SchedulerAccess.Current?.Actor ?? "system", s.Now);
        var updated = row with { ReservationChanges = row.ReservationChanges.Add(receipt) };
        if (due.HasValue)
        {
            updated = updated with { Version = receipt.Version, ScheduledAtUtc = due.Value,
                AttemptDueAtUtc = due.Value, DelaySeconds = null };
            await s.CommitAsync(new(Executions: [updated]));
        }
        else await s.CancelActiveAsync(updated);
        return receipt;
    }, ct);
}
