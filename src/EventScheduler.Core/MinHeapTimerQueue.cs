namespace EventScheduler;

/// <summary>四叉最小堆，同一触发时刻按插入顺序出队。</summary>
public sealed class MinHeapTimerQueue : ISchedulerTimerQueue
{
    private readonly PriorityQueue<ScheduledTimer,(long Ticks,long Sequence)> _queue = new();
    private long _sequence;
    public int Count => _queue.Count;
    public void Enqueue(ScheduledTimer timer) => _queue.Enqueue(timer,(timer.AtUtc.UtcTicks,++_sequence));
    public bool TryPeek(out ScheduledTimer timer) => _queue.TryPeek(out timer,out _);
    public bool TryDequeue(out ScheduledTimer timer) => _queue.TryDequeue(out timer,out _);
    public void Clear() { _queue.Clear(); _sequence=0; }
}
