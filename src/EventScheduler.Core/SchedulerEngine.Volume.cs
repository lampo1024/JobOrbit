namespace EventScheduler;

/// <summary>概览按浏览器时区显示的任务量，Start 为区间起点的 Unix 毫秒数。</summary>
internal sealed record VolumeBucket(long Start, long Count);

/// <summary>同一历史快照派生的三个时间序列，AsOfUtc 供面板排除重叠的实时创建事件。</summary>
internal sealed record ExecutionVolume(DateTimeOffset AsOfUtc, VolumeBucket[] Minute, VolumeBucket[] Hour, VolumeBucket[] Day);

/// <summary>生成概览任务量的时间边界，交由 IExecutionVolumeStore 在调度循环外一次聚合。</summary>
public sealed partial class SchedulerEngine
{
    // 冷启动和命中缓存都按相同的自然日边界移动。夏令时回拨时保留两个独立的小时。
    private static (long[] Minutes, long[] Hours, long[] Days) Boundaries(TimeZoneInfo zone, DateTimeOffset now)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var minute = now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerMinute;
        var hour = minute - local.Minute * TimeSpan.TicksPerMinute;
        var minutes = Enumerable.Range(0, 60).Select(i => minute - (59 - i) * TimeSpan.TicksPerMinute).ToArray();
        var hours = Enumerable.Range(0, 24).Select(i => hour - (23 - i) * TimeSpan.TicksPerHour).ToArray();
        // 自然日按当地零点换算，避免夏令时切换日被固定的 24 小时截断。
        var days = Enumerable.Range(0, 30).Select(i =>
        {
            var start = local.Date.AddDays(i - 29);
            while (zone.IsInvalidTime(start)) start = start.AddMinutes(1);
            var offset = zone.IsAmbiguousTime(start) ? zone.GetAmbiguousTimeOffsets(start).Max() : zone.GetUtcOffset(start);
            return new DateTimeOffset(start, offset).UtcTicks;
        }).ToArray();

        return (minutes, hours, days);
    }

    private async Task<ExecutionVolume?> LoadVolumeAsync(TimeZoneInfo zone, DateTimeOffset now, CancellationToken ct)
    {
        if (_store is not IExecutionVolumeStore store) return null;
        var scope = await HistoryScopeAsync(new(), ct);
        var (minutes, hours, days) = Boundaries(zone, now);
        // 合并三种粒度的边界后只扫描一次。逆序累加得到各起点至当前的累计数，相减即可复原任意区间。
        var starts = days.Concat(hours).Concat(minutes).Distinct().Order().ToArray();
        var counts = await store.CountByTimeAsync(starts, now.UtcTicks, scope, ct);
        var suffix = new Dictionary<long, long>();
        long total = 0;
        for (var i = starts.Length - 1; i >= 0; i--) suffix[starts[i]] = total += counts[i];
        VolumeBucket[] Series(long[] keys) => keys.Select((key, i) => new VolumeBucket(
            new DateTimeOffset(key, TimeSpan.Zero).ToUnixTimeMilliseconds(),
            suffix[key] - (i + 1 < keys.Length ? suffix[keys[i + 1]] : 0))).ToArray();
        return new(now, Series(minutes), Series(hours), Series(days));
    }

    // 已缓存窗口只需平移时间轴并把本次创建量累加到对应的左闭区间，返回新数组以免影响正在序列化的响应。
    private static ExecutionVolume AdvanceVolume(ExecutionVolume source, TimeZoneInfo zone, DateTimeOffset now, List<long> created)
    {
        var (minutes, hours, days) = Boundaries(zone, now);
        VolumeBucket[] Move(VolumeBucket[] previous, long[] keys)
        {
            var totals = previous.ToDictionary(point => point.Start, point => point.Count);
            var result = keys.Select(key => new DateTimeOffset(key, TimeSpan.Zero).ToUnixTimeMilliseconds())
                .Select(start => new VolumeBucket(start, totals.GetValueOrDefault(start))).ToArray();
            foreach (var ticks in created)
            {
                var index = Array.BinarySearch(keys, ticks);
                if (index < 0) index = ~index - 1;
                if (index >= 0) result[index] = result[index] with { Count = result[index].Count + 1 };
            }
            return result;
        }
        return new(now, Move(source.Minute, minutes), Move(source.Hour, hours), Move(source.Day, days));
    }
}
