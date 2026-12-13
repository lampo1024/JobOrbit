namespace EventScheduler;

/// <summary>失败分类的执行数和去重任务数。仅向面板公开分类键，不展示任意异常原文。</summary>
internal sealed record FailureCount(string Cause, int Count, int Jobs);
/// <summary>按任务汇总已结束执行的实际占用，P95 取单次执行累计工作量的最近秩。</summary>
internal sealed record CostRank(Guid JobId, long TotalMs, int Count, long P95Ms, long RetryMs);
/// <summary>活跃概览的有限输出，最多六个失败类别和五个任务。</summary>
internal sealed record AnalysisSummary(Guid Id, DateTimeOffset AsOfUtc, Backlog Queue, bool Supported,
    FailureCount[] Failures, CostRank[] Costs, int Executions, int Jobs, SlowSummary Slow);

/// <summary>单个授权面板的 24 小时滑动窗口。首屏与事件流重叠的终态按执行 ID 去重，切页即释放。</summary>
internal sealed class LiveAnalysis(TimeZoneInfo zone)
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly SlowTaskWindow _slow = new(zone);
    private readonly PriorityQueue<ExecutionFact, long> _expiry = new();
    private readonly HashSet<Guid> _seen = [];
    private readonly Dictionary<string, Dictionary<Guid, int>> _failures = [];
    private readonly Dictionary<Guid, JobCost> _costs = [];
    private int _executions;
    private CostRank[] _ranks = [];
    private FailureCount[] _counts = [];
    private bool _changed;

    /// <summary>保留每种实际耗时的频数。只有前五名需要求分位数，无须对全部执行反复排序。</summary>
    private sealed class JobCost
    {
        private readonly SortedDictionary<long, int> _samples = [];
        private int _count;
        internal long Total { get; private set; }
        private long _retry;

        /// <summary>计入新终态或移除已过期的样本。</summary>
        /// <param name="row">带有占用时间的记录。</param><param name="sign">新增为一，移出为负一。</param>
        /// <returns>该任务保留的执行数。</returns>
        internal int Apply(ExecutionFact row, int sign)
        {
            var ms = row.WorkMs!.Value;
            Total += sign * ms;
            _retry += sign * row.RetryMs;
            var count = _samples.GetValueOrDefault(ms) + sign;
            if (count == 0) _samples.Remove(ms);
            else _samples[ms] = count;
            return _count += sign;
        }

        /// <summary>只在需要展示该任务时计算分位数。</summary>
        /// <param name="id">任务标识。</param><returns>累计与重试耗时排名项。</returns>
        internal CostRank Rank(Guid id)
        {
            var rank = (int)Math.Ceiling(_count * 0.95m);
            long p95 = 0;
            foreach (var (ms, count) in _samples)
                if ((rank -= count) <= 0) { p95 = ms; break; }
            return new(id, Total, _count, p95, _retry);
        }
    }

    private void Accumulate(ExecutionFact fact, int sign)
    {
        if (fact.Cause is { } key)
        {
            if (!_failures.TryGetValue(key, out var group)) _failures[key] = group = [];
            var count = group.GetValueOrDefault(fact.JobId) + sign;
            if (count > 0) group[fact.JobId] = count;
            else group.Remove(fact.JobId);
            if (group.Count == 0) _failures.Remove(key);
        }
        if (fact.WorkMs.HasValue)
        {
            _executions += sign;
            if (!_costs.TryGetValue(fact.JobId, out var job)) _costs[fact.JobId] = job = new();
            if (job.Apply(fact, sign) == 0) _costs.Remove(fact.JobId);
        }
    }

    /// <summary>按执行标识协调首次聚合与通知重叠的部分。超过一天的历史只计入按天汇总。</summary>
    /// <param name="fact">轻量终态投影。</param><param name="now">当前采样时间。</param>
    internal void Add(ExecutionFact fact, DateTimeOffset now)
    {
        if (fact.Finished <= now.AddHours(-24))
        {
            _slow.Add(fact);
            return;
        }
        if (!_seen.Add(fact.Id)) return;
        _slow.Add(fact);
        _expiry.Enqueue(fact, fact.Finished.UtcTicks);
        Accumulate(fact, 1);
        _changed = true;
    }

    /// <summary>同权限连接共享一个窗口，只有终态新增或过期时才重算排名。</summary>
    /// <param name="now">采样截止时间。</param><param name="queue">实时队列状态。</param>
    /// <param name="from">七日窗口起点。</param><param name="supported">存储是否具备分析能力。</param>
    /// <returns>只包含聚合值的不可变快照。</returns>
    internal AnalysisSummary Sample(DateTimeOffset now, Backlog queue, DateTimeOffset from, bool supported)
    {
        var cutoff = now.AddHours(-24).UtcTicks;
        while (_expiry.TryPeek(out var row, out var ticks) && ticks <= cutoff)
        {
            _expiry.Dequeue();
            _seen.Remove(row.Id);
            Accumulate(row, -1);
            _changed = true;
        }
        if (_changed)
        {
            _counts = _failures.Select(pair => new FailureCount(pair.Key, pair.Value.Values.Sum(), pair.Value.Count))
                .OrderByDescending(x => x.Count).ThenBy(x => x.Cause).ToArray();
            _ranks = _costs.OrderByDescending(x => x.Value.Total).ThenBy(x => x.Key)
                .Take(5).Select(x => x.Value.Rank(x.Key)).ToArray();
            _changed = false;
        }
        return new(_id, now, queue, supported, _counts, _ranks, _executions, _costs.Count, _slow.Snapshot(from));
    }
}
