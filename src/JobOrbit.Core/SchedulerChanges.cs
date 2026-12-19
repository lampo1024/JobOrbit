using System.Threading.Channels;

namespace JobOrbit;

/// <summary>调度线程发布已提交的记录，管理连接各自合并同一主键的连续变化。发送和脱敏均在调度线程外完成。</summary>
internal sealed class SchedulerChanges
{
    private readonly object _gate = new();
    private volatile Subscription[] _subscribers = [];

    /// <summary>订阅当前账号可见的数据。</summary>
    /// <param name="access">权限快照。</param><returns>随连接释放的独立订阅。</returns>
    internal Subscription Subscribe(SchedulerAccess access)
    {
        var subscription = new Subscription(this, access);
        lock (_gate) _subscribers = [.. _subscribers, subscription];
        return subscription;
    }

    /// <summary>将同一浏览器的分页请求和事件流关联。连接标识不能替代权限校验。</summary>
    /// <param name="id">随机连接标识。</param><param name="access">当前请求的授权。</param>
    /// <returns>只有账号、分组和权限一致的连接才能接收本次分页的增量。</returns>
    internal Subscription? Find(Guid id, SchedulerAccess access) =>
        _subscribers.FirstOrDefault(s => s.Id == id && s.Access.Actor == access.Actor &&
            s.Access.Groups.Order().SequenceEqual(access.Groups.Order()) &&
            s.Access.Permissions.Order().SequenceEqual(access.Permissions.Order()));

    /// <summary>在已提交的状态应用到内存后收集记录，网络背压不阻塞调度。</summary>
    /// <param name="add">只修改当前批次的同步委托。</param>
    internal void Publish(Action<Batch, SchedulerAccess> add)
    {
        foreach (var sub in _subscribers) sub.Enqueue(add);
    }

    /// <summary>保留合并前的状态，用于判断是否首次进入统计窗口或离开活动列表。</summary>
    internal sealed record ExecutionUpdate(ExecutionRecord Row, ExecutionStatus? Before);

    /// <summary>一次推送的有界变更集，存放不可变记录引用，不在写入路径复制日志或序列化数据。</summary>
    internal sealed class Batch
    {
        internal readonly Dictionary<Guid, JobRecord> Jobs = [];
        internal readonly Dictionary<Guid, TriggerRecord> Triggers = [];
        internal readonly Dictionary<Guid, ExecutionUpdate> Executions = [];
        internal readonly HashSet<Guid> Journals = [];
        internal readonly Dictionary<Guid, WorkflowRecord> Workflows = [];
        internal readonly List<ManagementEntry> Entries = [];
        internal RuntimeSettings? Settings;
        internal bool ExecutionLogResized;
        internal MaintenanceStatus? Maintenance;
        internal MaintenanceProgress? MaintenanceProgress;
        internal OperationsPolicy? Operations;
        internal bool HealthChanged;
        internal bool LimitsChanged => Operations != null;
        internal GroupDirectory? Groups;
        internal bool Reset;
        internal int Count => Jobs.Count + Triggers.Count + Executions.Count + Journals.Count + Workflows.Count + Entries.Count
            + (HealthChanged ? 1 : 0) + (Groups == null ? 0 : 1) + (LimitsChanged ? 1 : 0) + (Maintenance == null ? 0 : 1);
    }

    /// <summary>每个连接只保留一批待发送的记录，超出上限时用一次重新同步替代不完整的增量。</summary>
    internal sealed class Subscription(SchedulerChanges owner, SchedulerAccess access) : IDisposable
    {
        private readonly Channel<bool> _signal = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleReader = true, AllowSynchronousContinuations = false
        });
        private readonly object _gate = new();
        private Batch _batch = new();
        internal Guid Id { get; } = Guid.NewGuid();
        internal SchedulerAccess Access { get; } = access;
        // 仅节点页保持名册基线，离开时释放，按现有 SSE 心跳发送增量。
        internal SchedulerNode[]? Nodes;
        // 只由带有当前授权连接标识的资源请求开启，离开监控页面即停止发送。
        internal volatile bool HostResources;
        // 分组明细只发送给资源监控页，运行概览复用进程采样，不接收工作组目录。
        internal volatile bool WorkerCapacity;
        internal volatile LiveExecutionPage? Page;
        internal volatile LiveDelayedPlans? Plans;
        internal volatile string? Analysis;
        internal volatile AnalysisSummary? PreviousAnalysis;
        // 超过常规补跑批量的两倍时，慢连接无需继续堆积执行报告。
        private const int Limit = 256;

        /// <summary>只唤醒一次读取，避免工作线程频繁上报进度时排队。</summary>
        /// <param name="add">当前提交的记录收集逻辑。</param>
        internal void Enqueue(Action<Batch, SchedulerAccess> add)
        {
            lock (_gate)
            {
                if (_batch.Reset) return;
                var empty = _batch.Count == 0 && _batch.MaintenanceProgress == null;
                add(_batch, Access);
                if (_batch.Count > Limit) _batch = new() { Reset = true, MaintenanceProgress = _batch.MaintenanceProgress };
                var urgent = _batch.MaintenanceProgress != null;
                if (empty && (_batch.Count != 0 || _batch.Reset || urgent)) _signal.Writer.TryWrite(urgent);
            }
        }

        /// <summary>短暂合并同一轮调度产生的状态和日志更新，然后交换待发送缓冲。</summary>
        /// <param name="ct">连接取消令牌。</param><returns>已脱离写线程的独立批次。</returns>
        internal async Task<Batch> ReadAsync(CancellationToken ct)
        {
            // 维护批次之间只间隔 100 毫秒。进度优先发送，其他事件仍按原窗口合并。
            var urgent = await _signal.Reader.ReadAsync(ct);
            if (!urgent) await Task.Delay(200, ct);
            lock (_gate)
            {
                var batch = _batch;
                _batch = new();
                return batch;
            }
        }

        /// <summary>连接关闭时移除订阅和分页状态。</summary>
        public void Dispose()
        {
            lock (owner._gate) owner._subscribers = owner._subscribers.Where(s => s != this).ToArray();
        }
    }
}
