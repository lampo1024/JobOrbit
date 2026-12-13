namespace EventScheduler;

/// <summary>持续慢任务的每日计数合计。Hits 与阈值列表一一对应，Days 表示有效样本覆盖的自然日数。</summary>
internal sealed record SlowTask(Guid JobId, int Count, int Days, double MeanMs, long PeakMs, int[] Hits);
/// <summary>概览首次读取完整候选集，后续只发送发生变化的任务及需要移除的标识。</summary>
internal sealed record SlowSummary(DateTimeOffset FromUtc, int[] Limits, int Jobs, int Executions, SlowTask[] Items, Guid[] Removed);

/// <summary>按浏览器时区保留七个自然日的紧凑计数，单次耗时沿用执行历史的最后一次尝试口径。</summary>
internal sealed class SlowTaskWindow(TimeZoneInfo zone)
{
    // 秒级到分钟级的阈值均预先计数，切换阈值不扫描数据库或执行明细。
    private static readonly int[] Limits = [1, 5, 10, 30, 60, 300];
    private readonly Dictionary<Guid, Dictionary<DateOnly, Day>> _jobs = [];
    private readonly Dictionary<Guid, SlowTask> _candidates = [];
    private readonly HashSet<Guid> _dirty = [];
    private DateOnly _first;
    private int _executions;

    /// <summary>单个任务一天只占用一组计数器，无需常驻七天的每次执行。</summary>
    private sealed class Day
    {
        internal int Count;
        internal long Total;
        internal long Peak;
        internal readonly int[] Hits = new int[Limits.Length];
    }

    /// <summary>只纳入有起止时间的终态，失败重试后的短执行不会因等待时间过长被误判。</summary>
    /// <param name="row">一次新结束的执行。</param>
    internal void Add(ExecutionFact row)
    {
        if (row.DurationMs is not { } ms) return;
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(row.Finished, zone).DateTime);
        if (date < _first) return;
        if (!_jobs.TryGetValue(row.JobId, out var days)) _jobs[row.JobId] = days = [];
        if (!days.TryGetValue(date, out var day)) days[date] = day = new();
        _executions++;
        day.Count++;
        day.Total += ms;
        day.Peak = Math.Max(day.Peak, ms);
        for (int i = 0; i < Limits.Length; i++) if (ms >= Limits[i] * 1000L) day.Hits[i]++;
        _dirty.Add(row.JobId);
    }

    /// <summary>当地日期切换时淘汰过期计数，只重新计算有变化的任务。</summary>
    /// <param name="from">最早保留的自然日零点。</param><returns>当前可供选择的慢任务候选快照。</returns>
    internal SlowSummary Snapshot(DateTimeOffset from)
    {
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        if (first != _first)
        {
            _first = first;
            foreach (var (id, days) in _jobs)
                foreach (var day in days.Keys.Where(k => k < first).ToArray())
                {
                    _executions -= days[day].Count;
                    days.Remove(day);
                    _dirty.Add(id);
                }
        }
        foreach (var id in _dirty)
        {
            var days = _jobs[id];
            var count = days.Values.Sum(day => day.Count);
            if (count == 0) _jobs.Remove(id);
            if (count == 0 || days.Values.Sum(day => day.Hits[0]) * 5L < count * 4L)
            {
                _candidates.Remove(id);
                continue;
            }
            var hits = Enumerable.Range(0, Limits.Length).Select(i => days.Values.Sum(day => day.Hits[i])).ToArray();
            _candidates[id] = new(id, count, days.Count, days.Values.Sum(d => d.Total) / (double)count,
                days.Values.Max(d => d.Peak), hits);
        }
        _dirty.Clear();
        return new(from, Limits, _jobs.Count, _executions, _candidates.Values.ToArray(), []);
    }
}
