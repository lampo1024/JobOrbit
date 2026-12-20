namespace JobOrbit;

/// <summary>
/// 单次尝试的实时事件，由 SchedulerEngine 生成，管理端通过现有事件流发送。
/// 只保留显示所需的元数据，不引用执行快照、请求、业务日志或异常正文。
/// </summary>
internal sealed record ExecutionLogEntry(DateTimeOffset AtUtc, Guid ExecutionId, string JobKey, string JobName,
    int Attempt, string Phase, long? DurationMs, bool WillRetry);

/// <summary>管理端的日志窗口。容量变化或游标过期时，以最新可见窗口替换客户端缓冲。</summary>
internal sealed record ExecutionLogWindow(int Capacity, bool Replace, ExecutionLogEntry[] Entries);

/// <summary>为管理端保留短期执行轨迹，独立于按执行 ID 合并的列表更新和持久化的尝试报告。</summary>
public sealed partial class SchedulerEngine
{
    // 环形缓冲按节点限量。调度线程负责开始和结束，Worker 在实际取得处理器后报告执行中。
    private readonly object _logGate = new();
    private (Guid JobId, string Group, ExecutionLogEntry Entry)[] _executionLog = [];
    private long _logFloor;
    private long _logCursor;

    // 扩容沿用原游标和最早有效位置，避免旧槽位复活。锁独立于数组，Worker 不会写入已替换的数组。
    private void ResizeExecutionLog(int capacity)
    {
        lock (_logGate)
        {
            if (_executionLog.Length == capacity) return;
            var resized = new (Guid, string, ExecutionLogEntry)[capacity];
            _logFloor = Math.Max(_logFloor, _logCursor - capacity);
            for (var i = _logFloor; i < _logCursor; i++)
                resized[i % capacity] = _executionLog[i % _executionLog.Length];
            _executionLog = resized;
        }
    }

    // 同一执行的重试会复用 ID。仅状态越过 Running 边界时写入，避免取消申请和死信复核产生重复日志。
    private void LogTransition(ExecutionRecord row, ExecutionStatus? before)
    {
        if (row.Status == ExecutionStatus.Running && before != ExecutionStatus.Running)
            LogAttempt(row, "Started", row.StartedAtUtc!.Value);
        else if (before == ExecutionStatus.Running && row.Status != ExecutionStatus.Running &&
                 !row.Attempts.IsDefaultOrEmpty && row.Attempts[^1].Number == row.Attempt)
        {
            var last = row.Attempts[^1];
            // 崩溃恢复时只能确定发现中断的时间，不能把停机时长当作业务执行耗时。
            long? duration = last.Outcome == AttemptOutcome.Interrupted ? null :
                Math.Max(0, (long)(last.FinishedAtUtc - last.StartedAtUtc).TotalMilliseconds);
            LogAttempt(row, last.Outcome.ToString(), last.FinishedAtUtc, duration);
        }
    }

    // 先写事件，再由同一阶段的提交或 Journal 通知唤醒 SSE，短任务在一帧内也能保留完整顺序。
    private void LogAttempt(ExecutionRecord row, string phase, DateTimeOffset at, long? duration = null)
    {
        var job = row.Snapshot;
        var name = string.IsNullOrWhiteSpace(job.Name) ? job.Key : job.Name;
        var entry = new ExecutionLogEntry(at, row.Id, job.Key, name, row.Attempt, phase, duration,
            row.Status == ExecutionStatus.RetryWaiting);
        lock (_logGate)
        {
            _executionLog[_logCursor % _executionLog.Length] = (row.JobId, job.Group, entry);
            _logCursor++;
            _logFloor = Math.Max(_logFloor, _logCursor - _executionLog.Length);
        }
    }

    /// <summary>按连接游标补发仍在内存中的事件。通过调度邮箱同时核对执行时分组和当前分组。</summary>
    /// <param name="cursor">该连接已处理的位置，首连或重新同步时传负一。</param>
    /// <param name="ct">连接取消令牌。</param>
    /// <returns>已读取位置和当前账号可见的有序日志，游标不对浏览器公开。</returns>
    internal ValueTask<(long Cursor, ExecutionLogWindow? Window)> ReadExecutionLogAsync(long cursor, CancellationToken ct)
    {
        lock (_logGate)
            if (_logCursor == cursor) return ValueTask.FromResult<(long, ExecutionLogWindow?)>((cursor, null));
        return new(SendAsync<(long, ExecutionLogWindow?)>(s =>
        {
            var entries = new List<ExecutionLogEntry>();
            lock (s._logGate)
            {
                var end = s._logCursor;
                for (var i = Math.Max(cursor, s._logFloor); i < end; i++)
                {
                    var item = s._executionLog[i % s._executionLog.Length];
                    if (SchedulerAccess.Current?.Contains(item.Group) == true &&
                        s._jobs.TryGetValue(item.JobId, out var job) && Visible(job))
                        entries.Add(item.Entry);
                }
                return ValueTask.FromResult<(long, ExecutionLogWindow?)>((end,
                    new(s._executionLog.Length, cursor < s._logFloor, entries.ToArray())));
            }
        }, ct));
    }
}
