using System.Diagnostics;

namespace JobOrbit.AdminApi;

/// <summary>
/// 管理 API 与事件流共用的进程快照。只描述当前面板所在的宿主，不能推算其他主备节点的资源。
/// </summary>
/// <param name="AtUtc">采样时间。</param><param name="UptimeSeconds">进程存活秒数，平台不支持时为空。</param>
/// <param name="Processors">运行时可用的逻辑处理器数量。</param><param name="CpuPercent">采样区间内的进程 CPU 使用率。</param>
/// <param name="WorkingSetBytes">进程驻留内存。</param><param name="ManagedBytes">托管对象估算大小。</param>
/// <param name="Gen2Collections">进程启动后累计第 2 代回收次数。</param>
/// <param name="Threads">线程池已有线程数。</param><param name="BusyThreads">正在处理工作的线程池工作线程数。</param>
/// <param name="QueuedItems">线程池待处理项，不含调度器内部的待执行任务。</param>
internal sealed record HostResourcePoint(DateTimeOffset AtUtc, long? UptimeSeconds, int Processors, double? CpuPercent,
    long? WorkingSetBytes, long ManagedBytes, int Gen2Collections, int Threads, int BusyThreads, long QueuedItems)
{
    // 仅在资源监控页发送时附加，不写进共享采样缓存，避免空闲时排队时长停在旧值。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SchedulerHealth? Health { get; init; }
}

/// <summary>
/// 同一个管理面板的多个标签页共享最近两分钟的采样。不创建后台服务，不持有进程句柄，不进入调度邮箱。
/// </summary>
internal sealed class HostResourceMonitor
{
    // 常规推送每 5 秒一次。只保留 24 个间隔及其起点，切换页面时复用已有趋势。
    internal const int IntervalSeconds = 5;
    private readonly Queue<HostResourcePoint> _points = new(25);
    private long _lastTick;
    private TimeSpan? _lastCpu;
    private long? _startedTick;

    /// <summary>首次进入、手动刷新或断线重连时返回最近的连续采样。</summary>
    /// <returns>按时间升序排列的只读快照副本。</returns>
    internal HostResourcePoint[] Window()
    {
        lock (_points)
        {
            Read();
            return _points.ToArray();
        }
    }

    /// <summary>只读取轻量运行时计数器，短时间重复调用共享同一样本。</summary>
    /// <returns>最新采样，无法测量的指标保持为空。</returns>
    internal HostResourcePoint Read()
    {
        lock (_points)
        {
            var tick = Stopwatch.GetTimestamp();
            var seconds = Stopwatch.GetElapsedTime(_lastTick, tick).TotalSeconds;
            // 给相邻推送留出少量计时抖动余量，避免并发打开多个面板产生密集采样。
            if (_points.Count > 0 && seconds < IntervalSeconds - 0.25) return _points.Last();
            if (seconds > 3 * IntervalSeconds)
            {
                _points.Clear();
                _lastCpu = null;
            }
            var now = DateTimeOffset.UtcNow;
            var processors = Environment.ProcessorCount;
            var cpu = TryMeasure(() => Environment.CpuUsage.TotalTime);
            double? usage = cpu is { } current && _lastCpu is { } previous && current >= previous && seconds > 0
                ? Math.Clamp((current - previous).TotalSeconds / seconds / processors * 100, 0, 100)
                : null;
            if (_startedTick == null)
            {
                // 启动时刻只读一次，后续用单调时钟计算运行时长，避免系统校时造成倒退。
                var started = TryMeasure(() =>
                {
                    using var process = Process.GetCurrentProcess();
                    return process.StartTime.ToUniversalTime();
                });
                if (started.HasValue)
                    _startedTick = tick - (long)((now.UtcDateTime - started.Value).TotalSeconds * Stopwatch.Frequency);
            }
            ThreadPool.GetMaxThreads(out var max, out _);
            ThreadPool.GetAvailableThreads(out var free, out _);
            var point = new HostResourcePoint(now,
                _startedTick is { } start ? Math.Max(0, (long)Stopwatch.GetElapsedTime(start, tick).TotalSeconds) : null,
                processors, usage, TryMeasure(() => Environment.WorkingSet), GC.GetTotalMemory(false),
                GC.CollectionCount(2), ThreadPool.ThreadCount, Math.Max(0, max - free), ThreadPool.PendingWorkItemCount);
            if (_points.Count == 25) _points.Dequeue();
            _points.Enqueue(point);
            _lastTick = tick;
            _lastCpu = cpu;
            return point;
        }
    }

    // 部分容器没有进程计数器权限。单个指标不可读时不影响其他指标和业务推送。
    private static T? TryMeasure<T>(Func<T> read) where T : struct
    {
        try { return read(); }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or IOException or System.Security.SecurityException) { return null; }
    }
}
