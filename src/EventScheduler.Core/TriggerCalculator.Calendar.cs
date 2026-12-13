namespace EventScheduler;

/// <summary>预览、补偿和调度共用本地日历过滤，跳过不允许的整段时间，避免逐秒扫描休息日。</summary>
internal sealed partial class TriggerCalculator
{
    private static bool Closed(ScheduleCalendar calendar, DateOnly day) =>
        calendar.Excluded?.Contains(day) == true || calendar.Workdays && calendar.ExtraWorkdays?.Contains(day) != true
        && (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || calendar.Holidays?.Contains(day) == true);

    /// <summary>起点包含，截止点排除。跨午夜窗口按每个候选点所在本地日期判定。</summary>
    /// <param name="rule">已验证规则。</param><param name="at">候选时间。</param><returns>该时间能否触发。</returns>
    internal static bool Allowed(TriggerDefinition rule, DateTimeOffset at)
    {
        if (at < rule.StartAtUtc || at >= rule.EndAtUtc) return false;
        if (rule.Calendar is not { } c) return true;
        var local = TimeZoneInfo.ConvertTime(at, TimeZoneInfo.FindSystemTimeZoneById(rule.TimeZoneId)).DateTime;
        return !Closed(c, DateOnly.FromDateTime(local)) && (c.Open is not { } open || TimeOnly.FromDateTime(local).IsBetween(open, c.Close!.Value));
    }

    private static DateTimeOffset Boundary(TriggerDefinition d, DateTimeOffset at, bool forward)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(d.TimeZoneId);
        var local = TimeZoneInfo.ConvertTime(at, zone).DateTime;
        var day = local.Date;
        var c = d.Calendar!;
        var boundary = forward ? day.AddDays(1) : day;
        if (!Closed(c, DateOnly.FromDateTime(day)) && c.Open is { } open)
        {
            if (forward && open.ToTimeSpan() > local.TimeOfDay) boundary = day + open.ToTimeSpan();
            if (!forward && c.Close!.Value.ToTimeSpan() <= local.TimeOfDay) boundary = day + c.Close.Value.ToTimeSpan();
        }
        // 使用候选点当前偏移作近似下界，跨夏令时切换时收回偏移差，防止跳过重复时刻。
        var candidate = new DateTimeOffset(boundary, zone.GetUtcOffset(at)).ToUniversalTime();
        var shift = zone.GetUtcOffset(candidate) - zone.GetUtcOffset(at);
        if (forward && shift > TimeSpan.Zero || !forward && shift < TimeSpan.Zero) candidate -= shift;
        return forward ? (candidate > at ? candidate.AddTicks(-1) : at) : (candidate <= at ? candidate.AddTicks(-1) : at.AddTicks(-1));
    }

    /// <summary>从指定时刻向后找下一次有效计划，保持固定频率原有相位。</summary>
    /// <param name="t">触发器快照。</param><param name="after">排他下界。</param><returns>下一次可用时刻，耗尽时为空。</returns>
    public DateTimeOffset? Next(TriggerRecord t, DateTimeOffset after)
    {
        var d = t.Definition;
        if (d.MaxFires > 0 && t.Fired >= d.MaxFires) return null;
        // 限制空窗口搜索成本，避免不可能命中的规则卡住调度线程。
        for (var i = 0; i < 4096; i++)
        {
            if (NextRaw(t, after) is not { } at || at >= d.EndAtUtc || at.Year > 9980) return null;
            if (Allowed(d, at)) return at;
            var cursor = at < d.StartAtUtc ? d.StartAtUtc!.Value.AddTicks(-1) : Boundary(d, at, true);
            if (d.Kind is TriggerKind.FixedRate or TriggerKind.FixedDelay)
            {
                var ticks = TimeSpan.FromSeconds(d.IntervalSeconds).Ticks;
                after = at.AddTicks(Math.Max(0, (cursor - at).Ticks / ticks) * ticks);
            }
            else after = cursor;
        }
        return null;
    }

    /// <summary>按原计划反向查找最新允许时刻，防止错过补偿落在排除日内。</summary>
    /// <param name="t">规则。</param><param name="first">首个过期点。</param><param name="now">当前时间。</param>
    /// <returns>允许的最后一次计划时间。</returns>
    public DateTimeOffset Latest(TriggerRecord t, DateTimeOffset first, DateTimeOffset now)
    {
        var d = t.Definition;
        if (now >= d.EndAtUtc) now = d.EndAtUtc!.Value.AddTicks(-1);
        for (var i = 0; i < 4096 && now > first; i++)
        {
            var at = LatestRaw(t, first, now);
            if (Allowed(d, at)) return at;
            now = Boundary(d, at, false);
        }
        return first;
    }
}
