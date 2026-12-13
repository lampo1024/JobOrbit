using System.Collections.Concurrent;
using System.Text.Json;

namespace EventScheduler;

/// <summary>各概览卡片共用同一份缓存基线。只保留裁剪后的最近执行，不保留日志、结果和任务参数。</summary>
internal sealed record OverviewData(AnalysisSummary Analysis, ExecutionVolume? Volume, ExecutionRecord[] Records, bool CacheHit);

/// <summary>引擎级概览缓存。按可见分组、权限和时区隔离，在提交之后维护增量，不在调度线程聚合历史。</summary>
public sealed partial class SchedulerEngine
{
    private readonly object _overviewGate = new();
    private readonly Dictionary<string, OverviewEntry> _overview = [];
    // 防止大量时区或权限组合在长驻服务中无限累积。空闲期使用单调时钟，避免宿主业务时钟跳变。
    private const int MaxOverviewEntries = 24;
    private const long IdleMilliseconds = 15 * 60 * 1000;

    /// <summary>只转交每次提交所需的轻量数据。复核不应重复计入完成数。</summary>
    private sealed record OverviewChange(ExecutionRecord Row, bool Created, ExecutionFact? Finished);

    /// <summary>一个授权范围的查询合并锁和增量队列。请求锁永不阻塞单写者提交。</summary>
    private sealed class OverviewEntry(TimeZoneInfo zone, SchedulerAccess access)
    {
        internal readonly TimeZoneInfo Zone = zone;
        internal readonly SchedulerAccess Access = access;
        internal readonly SemaphoreSlim Reader = new(1, 1);
        internal readonly ConcurrentQueue<OverviewChange> Pending = new();
        internal readonly LiveAnalysis Window = new(zone);
        internal long Used = Environment.TickCount64;
        internal bool Supported;
        internal OverviewData? Last;
    }

    private static ExecutionRecord OverviewRow(ExecutionRecord row) => row with
    {
        Snapshot = row.Snapshot with { PayloadJson = null }, LiveReport = null,
        LastOutcome = row.Attempts.IsDefaultOrEmpty ? null : row.Attempts[^1].Outcome, Attempts = []
    };

    // 迁组和清理都可能改变历史成员，旧范围的统计不能继续展示。
    private void InvalidateOverview(string? oldGroup = null, string? newGroup = null)
    {
        lock (_overviewGate)
        {
            if (oldGroup == null) { _overview.Clear(); return; }
            foreach (var (key, entry) in _overview.ToArray())
                if (entry.Access.Contains(oldGroup) != entry.Access.Contains(newGroup!)) _overview.Remove(key);
        }
    }

    private void PublishOverview(ExecutionRecord row, ExecutionStatus? before)
    {
        lock (_overviewGate)
        {
            if (_overview.Count == 0) return;
            OverviewChange? delta = null;
            foreach (var (key, entry) in _overview)
            {
                // 过久无人访问或过载时丢弃整个基线，绝不截断增量后继续使用错误计数。
                if (Environment.TickCount64 - entry.Used > IdleMilliseconds || entry.Pending.Count >= 8192)
                {
                    _overview.Remove(key);
                    continue;
                }
                if (!entry.Access.Contains(row.Snapshot.Group) || !entry.Access.Contains(_jobs[row.JobId].Definition.Group)) continue;
                delta ??= new(OverviewRow(row), before == null,
                    row.IsTerminal && row.CompletedAtUtc.HasValue &&
                    before is not (ExecutionStatus.Succeeded or ExecutionStatus.Failed or ExecutionStatus.DeadLetter or ExecutionStatus.Cancelled or ExecutionStatus.Skipped)
                        ? ExecutionFact.From(row) : null);
                entry.Pending.Enqueue(delta);
            }
        }
    }

    /// <summary>命中时只消费已提交变更，共享队列状态、趋势、分时任务量和分析指标。冷读同一范围只查询一次。</summary>
    /// <param name="timeZoneId">浏览器时区。</param><param name="ct">请求取消令牌。</param>
    /// <returns>经双重授权范围隔离的概览摘要。</returns>
    internal async Task<OverviewData> OverviewAsync(string timeZoneId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId) || timeZoneId.Length > 128 ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var zone))
            throw new SchedulerValidationException("分析时区无效。");
        var access = SchedulerAccess.Current ?? throw new SchedulerAccessDeniedException();
        var key = JsonSerializer.Serialize(new { zone.Id, Groups = access.Groups.Order(), Permissions = access.Permissions.Order() });
        while (true)
        {
            OverviewEntry entry;
            lock (_overviewGate)
            {
                if (!_overview.TryGetValue(key, out entry!) || Environment.TickCount64 - entry.Used > IdleMilliseconds)
                {
                    if (_overview.Count >= MaxOverviewEntries)
                        _overview.Remove(_overview.MinBy(pair => pair.Value.Used).Key);
                    _overview[key] = entry = new(zone, access);
                }
                entry.Used = Environment.TickCount64;
            }
            await entry.Reader.WaitAsync(ct);
            try
            {
                var data = await ReadOverviewAsync(entry, ct);
                lock (_overviewGate)
                    if (_overview.GetValueOrDefault(key) == entry) return data;
                // 构建缓存期间发生迁组或清理，丢弃过期读结果。
            }
            finally { entry.Reader.Release(); }
        }
    }

    private async Task<OverviewData> ReadOverviewAsync(OverviewEntry entry, CancellationToken ct)
    {
        var prior = entry.Last;
        var current = await BacklogAsync(ct);
        var volume = prior?.Volume;
        var records = prior?.Records;
        var initial = current.At;
        if (prior == null)
        {
            var since = WeekStart(entry.Zone, initial);
            var facts = await AnalysisFactsAsync(since, initial, ct);
            volume = await LoadVolumeAsync(entry.Zone, initial, ct);
            var rows = _store is IExecutionHistoryStore
                ? (await QueryHistoryAsync(new(PageSize: 100), ct)).Items
                : await GetHistoryAsync(null, 100, ct);
            records = rows.Select(OverviewRow).ToArray();
            entry.Supported = facts != null;
            foreach (var row in facts ?? []) entry.Window.Add(row, initial);
            current = await BacklogAsync(ct);
        }

        var created = new List<long>();
        Dictionary<Guid, ExecutionRecord>? recent = null;
        while (entry.Pending.TryDequeue(out var change))
        {
            var row = change.Row;
            recent ??= records!.ToDictionary(x => x.Id);
            if (!recent.TryGetValue(row.Id, out var old) || old.Version < row.Version) recent[row.Id] = row;
            if (change.Created && (prior != null || row.CreatedAtUtc > initial)) created.Add(row.CreatedAtUtc.UtcTicks);
            if (entry.Supported && change.Finished is { } fact) entry.Window.Add(fact, current.At);
        }
        if (recent != null) records = recent.Values.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id).Take(100).ToArray();
        if (volume != null && (created.Count != 0 || current.At.UtcTicks / TimeSpan.TicksPerMinute != volume.AsOfUtc.UtcTicks / TimeSpan.TicksPerMinute))
            volume = AdvanceVolume(volume, entry.Zone, current.At, created);
        else if (volume != null) volume = volume with { AsOfUtc = current.At };
        var summary = entry.Window.Sample(current.At, current.Queue, WeekStart(entry.Zone, current.At), entry.Supported);
        return entry.Last = new(summary, volume, records!, prior != null);
    }

    // 当地自然日的零点在个别时区可能因夏令时不存在或出现两次。
    private static DateTimeOffset WeekStart(TimeZoneInfo zone, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).Date.AddDays(-6);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
