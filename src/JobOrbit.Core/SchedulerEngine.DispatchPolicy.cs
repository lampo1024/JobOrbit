using Microsoft.Extensions.Logging;

namespace JobOrbit;

/// <summary>所有派发入口统一在 SchedulerEngine 单写者循环中占用额度，无需轮询或另建 Worker 池。</summary>
public sealed partial class SchedulerEngine
{
    private readonly Dictionary<string, int> _groupRunning = new(StringComparer.Ordinal);
    private readonly Queue<long> _dispatchTimes = new();
    private int _freeReserved, _prioritized;
    private long _dispatched;
    private DateTimeOffset? _rateWakeAt;

    // 同优先级继续按任务轮转。让行 32 次后按就绪先后选取，持续的高优先级流量也无法长期插队。
    private ExecutionRecord? PickReady()
    {
        LinkedListNode<Guid>? selected = null;
        ExecutionRecord? best = null;
        var score = -1;
        var node = _readyJobs.First;
        while (node != null)
        {
            var current = node;
            node = node.Next;
            var id = current.Value;
            if (!_pending.TryGetValue(id, out var queue) || _runningByJob.GetValueOrDefault(id) >= JobLimit(id))
            {
                _readySince.Remove(id);
                _readyJobs.Remove(current);
                continue;
            }
            // 串行补跑、暂停的工作流不阻塞同一个任务的其他可执行实例。
            var row = queue.Select(key => _active[key]).FirstOrDefault(CanDispatch);
            if (row == null || !GroupAvailable(row.Snapshot.Group)) continue;
            var value = _dispatched - _readySince[id] >= 32 ? 11 : row.Snapshot.Priority;
            if (value <= score) continue;
            best = row;
            selected = current;
            score = value;
            // 默认全部优先级为零时仍为队首常数时间派发。
            if (!_policy.PriorityEnabled || _prioritized == 0 || score == 11) break;
        }
        if (selected != null)
        {
            _readySince.Remove(selected.Value);
            _readyJobs.Remove(selected);
        }
        return best;
    }

    private bool GroupAvailable(string group)
    {
        var rule = _options.WorkerGroups.GetValueOrDefault(group);
        var used = _groupRunning.GetValueOrDefault(group);
        if (rule is { MaxConcurrency: > 0 } && used >= rule.MaxConcurrency) return false;
        return used < (rule?.ReservedWorkers ?? 0) || _running.Count + _freeReserved < _policy.ConcurrencyLimit;
    }

    // 优先占用本组专属槽，释放时先归还共享槽，组内并发不会被重复计入全局容量。
    private void AccountWorker(string group, int delta)
    {
        if (!_options.WorkerGroups.TryGetValue(group, out var rule)) return;
        var before = _groupRunning.GetValueOrDefault(group);
        var after = before + delta;
        _freeReserved += Math.Min(before, rule.ReservedWorkers) - Math.Min(after, rule.ReservedWorkers);
        _groupRunning[group] = after;
    }

    private bool RateAvailable()
    {
        if (_limits.DispatchesPerSecond == 0) return true;
        // 先取墙上时间，避免两次采样之间的时钟推进被重复计入唤醒期限。
        var wall = Now;
        var now = _clock.GetTimestamp();
        while (_dispatchTimes.TryPeek(out var at) && _clock.GetElapsedTime(at, now) >= TimeSpan.FromSeconds(1))
            _dispatchTimes.Dequeue();
        if (_dispatchTimes.Count < _limits.DispatchesPerSecond) return true;
        // 以单调时钟计算滑动窗口，只在最早的名额释放时唤醒一次。
        _rateWakeAt = wall + (TimeSpan.FromSeconds(1) - _clock.GetElapsedTime(_dispatchTimes.Peek(), now));
        return false;
    }

    private volatile bool _closing;
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>宿主停机时停止外部接单，宽限期内保留调度循环处理完成回执。</summary>
    /// <param name="cancellationToken">宿主停机期限，早于配置期限时优先。</param><returns>后台服务退出任务。</returns>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _closing = true;
        if (_limits.DrainTimeoutSeconds > 0 && _ready.Task.IsCompletedSuccessfully)
        {
            // 邮箱满时主循环已有待处理命令，自然会观察到停机标记。
            _mailbox.Writer.TryWrite(new Command<bool>(_ => ValueTask.FromResult(true)));
            try { await _drained.Task.WaitAsync(TimeSpan.FromSeconds(_limits.DrainTimeoutSeconds), _clock, cancellationToken); }
            catch (TimeoutException) { _log.LogWarning("排空超时，未完成执行随持久化存储在下次启动时恢复。"); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        }
        await base.StopAsync(cancellationToken);
    }
}
