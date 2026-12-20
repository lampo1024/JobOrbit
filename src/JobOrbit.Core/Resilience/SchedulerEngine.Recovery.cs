namespace JobOrbit;

/// <summary>存储在持有独占权期间向引擎按页提供未完成记录，第三方存储仍可沿用完整快照。</summary>
internal interface IRecoveryPages
{
    bool CompactReservations { get; }
    string? StorageState { get; }
    int RetiredKeyDays { set; }
    /// <summary>在单写者启动期间按稳定索引读取，枚举结束前禁止在同一连接发起其他命令。</summary>
    /// <param name="ct">关闭令牌。</param><returns>有界的恢复页。</returns>
    IAsyncEnumerable<IReadOnlyList<ExecutionRecord>> ReadRecoveryAsync(CancellationToken ct);
}

/// <summary>恢复期间保留所有并发和去重语义，休眠预约只让索引和元数据常驻。</summary>
public sealed partial class SchedulerEngine
{
    private bool CompactReservations => _store is IRecoveryPages { CompactReservations: true };

    // 已受理的活跃执行必须在同一所有权会话内可读。版本不一致时停止调度，不能用精简快照执行。
    private async ValueTask<ExecutionRecord> FullRecordAsync(ExecutionRecord record)
    {
        if (!CompactReservations || record.Status != ExecutionStatus.Delayed) return record;
        var value = await _store.FindExecutionAsync(record.Id, _stop);
        return value is { Status: ExecutionStatus.Delayed } && value.Version == record.Version && value.Id == record.Id
            ? value : throw new InvalidOperationException("预约正文与恢复索引不一致，已停止派发。");
    }

    private async Task<int> RestorePagesAsync(IRecoveryPages source)
    {
        var interrupted = new List<ExecutionRecord>();
        var lastReport = Environment.TickCount64;
        await foreach (var page in source.ReadRecoveryAsync(_stop))
        {
            foreach (var row in page)
            {
                ApplyExecution(row);
                if (row.Status == ExecutionStatus.Running) interrupted.Add(row);
            }
            _restored += page.Count;
            ObserveQueues();
            // 首装历史会保留每个步骤，限制进度事件数量，避免为每页创建一条长期记录。
            if (Environment.TickCount64 - lastReport > 1000)
            {
                Initialization?.Report(94, $"已恢复 {_restored} 条，含 {_coldCount} 条休眠预约");
                lastReport = Environment.TickCount64;
            }
            _stop.ThrowIfCancellationRequested();
            await Task.Yield();
        }
        foreach (var row in interrupted) await RecoverRunningAsync(row);
        return interrupted.Count;
    }
}
