namespace JobOrbit;

/// <summary>向数据维护页公开内存存储的逻辑集合，避免内存模式显示并不存在的 MySQL 系统表。</summary>
public sealed partial class MemorySchedulerStore : IMaintenanceInventory
{
    /// <summary>在同一把提交锁内读取集合大小，避免归档时重复计算一条执行。</summary>
    /// <param name="ct">管理请求的取消令牌。</param>
    /// <returns>当前集合的计数快照，去重索引包含在用和已保留的键。</returns>
    public Task<MaintenanceInventory> ReadInventoryAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return Task.FromResult(new MaintenanceInventory(DateTimeOffset.UtcNow,
            [
                new("executions", _executions.Count),
                new("management", _entries.Count),
                new("operation_logs", _operations.Count),
                new("jobs", _jobs.Count),
                new("triggers", _triggers.Count),
                new("workflows", _workflows.Count),
                new("archive", _archive.Count),
                new("event_receipts", _events.Count),
                new("fire_keys", _fireKeys.Count),
                new("console", 1)
            ]));
        }
    }
}
