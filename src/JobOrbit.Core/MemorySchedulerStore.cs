namespace JobOrbit;

/// <summary>用于开发和测试；保留同一个实例可以模拟重启，不支持进程级持久化。</summary>
public sealed partial class MemorySchedulerStore : ISchedulerStore, IManagementHistory, IWorkflowStore, IConsoleStore
{
    private readonly Dictionary<Guid, WorkflowRecord> _workflows = new();
    /// <inheritdoc/>
    public Task<WorkflowRecord?> FindWorkflowAsync(Guid id, CancellationToken ct)
    {
        lock (_gate) return Task.FromResult(_workflows.GetValueOrDefault(id));
    }
    private readonly List<ManagementEntry> _entries = new();
    private readonly List<ManagementEntry> _operations = new();

    /// <inheritdoc/>
    public Task<ManagementEntry[]> ReadManagementAsync(ManagementFilter filter, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            HashSet<Guid?> acknowledged = filter.OperationsOnly ? [] :
                _entries.Where(e => e.Action == "告警确认" && e.Success).Select(e => e.Target).ToHashSet();
            // 从尾部直接读，避免 Enumerable.Reverse 在只需要一页时复制完整历史。
            static IEnumerable<ManagementEntry> NewestFirst(List<ManagementEntry> source)
            {
                for (var i = source.Count - 1; i >= 0; i--) yield return source[i];
            }
            IEnumerable<ManagementEntry> Recent(List<ManagementEntry> source) => NewestFirst(source).Where(e =>
            (string.IsNullOrWhiteSpace(filter.ReasonContains) || e.Reason?.Contains(filter.ReasonContains) == true) &&
            (filter.Acknowledged == null || filter.Acknowledged == acknowledged.Contains(e.Id)) &&
            (filter.Target == null || filter.Target == e.Target) && (filter.EntryId == null || filter.EntryId == e.Id) &&
            (!filter.Revisions || e.ProtectedConfig != null) &&
            (filter.BeforeVersion == null || e.Version < filter.BeforeVersion) &&
            (string.IsNullOrEmpty(filter.Actor) || e.Actor == filter.Actor) &&
            (string.IsNullOrEmpty(filter.Action) || e.Action == filter.Action) &&
            (filter.FromUtc == null || e.AtUtc >= filter.FromUtc) && (filter.ToUtc == null || e.AtUtc < filter.ToUtc)).Take(100);
            var entries = filter.OperationsOnly ? [] : Recent(_entries);
            // 两个集合各取至多一页，避免普通版本查询扫描运维历史。
            if (!filter.Revisions && filter.BeforeVersion == null && filter.Acknowledged != true &&
                (filter.OperationsOnly || filter.Action is null or "" or "数据归档" or "数据清理"))
                entries = Recent(_operations).Concat(entries).OrderByDescending(e => e.AtUtc).Take(100);
            return Task.FromResult(entries.Select(e => e with { Acknowledged = acknowledged.Contains(e.Id) }).ToArray());
        }
    }
    private readonly object _gate = new();
    private readonly Dictionary<Guid, JobRecord> _jobs = new();
    // 任务标识不可变，回收站也保留。避免每次写入执行进度都重建全量任务标识集合。
    private readonly HashSet<string> _jobKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, TriggerRecord> _triggers = new();
    private readonly Dictionary<Guid, ExecutionRecord> _executions = new();
    private readonly Dictionary<string, Guid> _fireKeys = new(StringComparer.Ordinal);
    internal int RetiredKeyDays { get; set; }
    internal TimeProvider Clock { get; set; } = TimeProvider.System;
    private readonly PriorityQueue<string, long> _keyExpirations = new();
    // 计数由持锁的写入方发布，探针不等清理锁。
    private volatile int _keyCount;
    internal int KeyCount => _keyCount;
    private bool _open;
    /// <inheritdoc/>
    public ConsoleState SavedConsole { get; private set; } = ConsoleState.Empty;

    public Task<StoreSnapshot> OpenAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_open) throw new InvalidOperationException("Store already owned.");
            _open = true;
            return Task.FromResult(new StoreSnapshot(_jobs.Values.ToArray(), _triggers.Values.ToArray(),
                _executions.Values.Where(x => !x.IsTerminal).ToArray(), _workflows.Values.ToArray()));
        }
    }

    public Task CommitAsync(StoreChange change, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_open) throw new InvalidOperationException("Store not open.");
            // 在修改任何数据前验证整个变更集，保证失败不产生部分提交。
            Validate(_jobs, change.Jobs, x => x.Id, x => x.Version);
            Validate(_triggers, change.Triggers, x => x.Id, x => x.Version);
            Validate(_executions, change.Executions, x => x.Id, x => x.Version);
            var newKeys = change.Jobs?.Count > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
            foreach (var j in change.Jobs ?? [])
                if (j.Version == 1 && (_jobKeys.Contains(j.Definition.Key) || newKeys?.Add(j.Definition.Key) == false))
                    throw new InvalidOperationException("Duplicate job key.");
            var localFireKeys = change.Executions?.Count > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
            foreach (var e in change.Executions ?? [])
                if (e.Version == 1 && (_fireKeys.ContainsKey(e.FireKey) || localFireKeys?.Add(e.FireKey) == false))
                    throw new InvalidOperationException("Duplicate fire key.");
            if (change.Workflow is { } flow)
            {
                Validate(_workflows, [flow], x => x.Id, x => x.Version);
                _workflows[flow.Id] = flow;
            }
            if (change.Delivery != null) SaveEvent(change.Delivery);
            if (change.Console != null) SavedConsole = change.Console;
            foreach (var entry in change.Entries ?? [])
                (entry.Operation == null ? _entries : _operations).Add(entry);
            foreach (var j in change.Jobs ?? [])
            {
                _jobs[j.Id] = j;
                if (j.Version == 1) _jobKeys.Add(j.Definition.Key);
            }
            foreach (var t in change.Triggers ?? []) _triggers[t.Id] = t;
            foreach (var e in change.Executions ?? []) { _executions[e.Id] = e; _fireKeys[e.FireKey] = e.Id; }
            _keyCount = _fireKeys.Count;
        }
        return Task.CompletedTask;
    }

    private static void Validate<T>(Dictionary<Guid, T> current, IReadOnlyList<T>? changes, Func<T, Guid> id, Func<T, long> version)
    {
        if (changes == null || changes.Count == 0) return;
        var seen = changes.Count > 1 ? new HashSet<Guid>() : null;
        foreach (var x in changes)
        {
            var expected = current.TryGetValue(id(x), out var old) ? version(old) + 1 : 1;
            if (seen?.Add(id(x)) == false || version(x) != expected) throw new InvalidOperationException("Store version conflict.");
        }
    }
    public Task<ExecutionRecord?> FindExecutionAsync(Guid id, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); lock (_gate) return Task.FromResult(_executions.GetValueOrDefault(id)); }
    public Task<ExecutionRecord?> FindByFireKeyAsync(string key, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); lock (_gate) return Task.FromResult(_fireKeys.TryGetValue(key, out var id) ? _executions.GetValueOrDefault(id) : null); }
    public Task<IReadOnlyList<ExecutionRecord>> HistoryAsync(Guid? jobId, int limit, CancellationToken ct)
    { ct.ThrowIfCancellationRequested(); lock (_gate) return Task.FromResult<IReadOnlyList<ExecutionRecord>>(_executions.Values.Where(x => jobId is null || x.JobId == jobId).OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).Take(limit).ToArray()); }
    public ValueTask DisposeAsync() { lock (_gate) _open = false; return ValueTask.CompletedTask; }
}
