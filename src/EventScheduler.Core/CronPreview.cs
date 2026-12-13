namespace EventScheduler;

/// <summary>
/// 为管理端预览 Cron 计划，复用 TriggerCalculator 的解析和首次执行边界。
/// 草稿不会进入调度队列、持久化存储或正式触发器的缓存。
/// </summary>
public static class CronPreview
{
    /// <summary>按调度时区推算未来五次命中时间，保留每次实际的时区偏移。</summary>
    /// <param name="cron">调度器支持的 Cron 表达式。</param>
    /// <param name="timeZoneId">规则所属的时区标识。</param>
    /// <param name="now">宿主时钟的当前时间，不包括这一时刻。</param>
    /// <param name="startAtUtc">已有触发器的可选开始时间，未来的起点可被命中。</param>
    /// <param name="limits">可选的日历和时间边界，不用于覆盖表达式及调度时区。</param>
    /// <returns>按时间递增排列的结果。没有后续匹配日期时提前结束。</returns>
    public static IReadOnlyList<DateTimeOffset> GetNextFive(string cron, string timeZoneId,
        DateTimeOffset now, DateTimeOffset? startAtUtc = null, TriggerDefinition? limits = null)
    {
        var calc = new TriggerCalculator([]);
        var d = calc.Validate(TriggerDefinition.Daily(cron, timeZoneId) with
        {
            StartAtUtc = startAtUtc,
            Calendar = limits?.Calendar,
            EndAtUtc = limits?.EndAtUtc,
            MaxFires = limits?.MaxFires ?? 0
        });
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var t = new TriggerRecord(Guid.Empty, Guid.Empty, 1, d, TriggerStatus.Active, null);
        var cursor = TriggerCalculator.InitialCursor(now, startAtUtc);
        var times = new List<DateTimeOffset>(5);
        // 逐次查找，跨年、闰日等稀疏规则不能用固定天数的窗口截断。
        while (times.Count < 5 && (d.MaxFires == 0 || times.Count < d.MaxFires) && calc.Next(t, cursor) is { } next)
        {
            times.Add(TimeZoneInfo.ConvertTime(next, zone));
            cursor = next.ToUniversalTime();
        }
        return times;
    }
}
