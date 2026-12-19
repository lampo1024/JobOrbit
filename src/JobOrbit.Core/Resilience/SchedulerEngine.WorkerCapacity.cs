namespace JobOrbit;

/// <summary>容量面板中的一个执行快照分组。调度器按快照分配工作槽，任务改组不会挪用旧执行的预留。</summary>
/// <param name="Name">原始分组名。</param><param name="MaxConcurrency">组上限，零表示随全局。</param>
/// <param name="Reserved">组专属工作槽。</param><param name="Critical">能否使用关键组接单预留。</param>
/// <param name="Running">已使用的槽位。</param><param name="Pending">就绪排队数。</param>
/// <param name="Retrying">等待重试数，等待时不占工作槽。</param>
internal sealed record WorkerGroupUsage(string Name, int MaxConcurrency, int Reserved, bool Critical,
    int Running, int Pending, int Retrying);

/// <summary>面板专用的只读容量投影，不携带系统配置修订、任务参数或用户信息。</summary>
/// <param name="MaxWorkers">启动时创建的异步工作循环数。</param><param name="CommandCapacity">命令通道容量。</param>
/// <param name="ReservedWorkers">专属工作槽总数。</param><param name="ReservedInUse">当前已用的专属工作槽。</param>
/// <param name="DispatchesPerSecond">当前每秒派发上限，零为不限。</param>
/// <param name="QueueThreshold">就绪队列告警阈值，零为关闭。</param>
/// <param name="Groups">首次返回配置组和活动组，随后仅返回该批执行涉及的组。</param>
internal sealed record WorkerCapacity(int MaxWorkers, int CommandCapacity, int ReservedWorkers, int ReservedInUse, int DispatchesPerSecond,
    int QueueThreshold, WorkerGroupUsage[] Groups);

/// <summary>复用 SchedulerEngine 的单写者提交索引，资源订阅只按变化的组读取数据，不扫描执行历史或未来预约。</summary>
public sealed partial class SchedulerEngine
{
    private readonly Dictionary<string, (int Running, int Pending, int Retrying)> _workerLoads = new(StringComparer.Ordinal);

    // 只为当前需要运行或重试的组保留计数。预约可长期休眠，到期转入就绪队列时再计入。
    private void TrackWorkerGroup(ExecutionRecord row, int delta)
    {
        if (row.Status == ExecutionStatus.Delayed) return;
        var group = row.Snapshot.Group;
        var load = _workerLoads.GetValueOrDefault(group);
        switch (row.Status)
        {
            case ExecutionStatus.Running: load.Running += delta; break;
            case ExecutionStatus.Pending: load.Pending += delta; break;
            case ExecutionStatus.RetryWaiting: load.Retrying += delta; break;
            default: return;
        }
        if (load == default) _workerLoads.Remove(group);
        else _workerLoads[group] = load;
    }

    /// <summary>在普通快照的同一次调度命令内补充组容量，仅供具备全局查看权限的管理请求使用。</summary>
    /// <param name="changed">空引用代表首次请求，空数组代表只有配置变化。</param>
    /// <param name="ct">来自请求或事件流的取消令牌。</param>
    /// <returns>同一时刻的全局调度快照和分组容量。</returns>
    internal Task<(SchedulerSnapshot Snapshot, WorkerCapacity Capacity)> WorkerCapacityAsync(string[]? changed, CancellationToken ct) =>
        SendAsync<(SchedulerSnapshot, WorkerCapacity)>(s =>
        {
            if (SchedulerAccess.Current is not { Global: true } access || !access.Allows("view"))
                throw new SchedulerAccessDeniedException();
            var names = changed ?? s._workerLoads.Keys.Concat(s._options.WorkerGroups.Keys)
                .Concat(s._critical).Distinct(StringComparer.Ordinal).ToArray();
            var groups = new WorkerGroupUsage[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                var name = names[i];
                var rule = s._options.WorkerGroups.GetValueOrDefault(name);
                var load = s._workerLoads.GetValueOrDefault(name);
                groups[i] = new(name, rule?.MaxConcurrency ?? 0, rule?.ReservedWorkers ?? 0,
                    s._critical.Contains(name), load.Running, load.Pending, load.Retrying);
            }
            var capacity = new WorkerCapacity(s._options.MaxWorkers, s._options.CommandCapacity,
                s.ReservedWorkers, s.ReservedWorkers - s._freeReserved, s._limits.DispatchesPerSecond,
                s._policy.AlertQueueThreshold, groups);
            return ValueTask.FromResult((s.GlobalSnapshot(), capacity));
        }, ct);
}
