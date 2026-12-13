using EventScheduler;

/// <summary>自定义日历示例：每月最后一个周一至周五的 UTC 02:00；不含法定节假日。</summary>
public sealed class LastWeekdayTriggerRule : ICustomTriggerRule
{
    public string Key => "last-weekday-utc";
    public DateTimeOffset? Next(TriggerDefinition definition, DateTimeOffset afterUtc)
    {
        var utc = afterUtc.ToUniversalTime();
        var at = InMonth(utc.Year, utc.Month);
        if (at > utc) return at;
        var following = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
        return InMonth(following.Year, following.Month);
    }
    public DateTimeOffset? Latest(TriggerDefinition definition, DateTimeOffset firstDueUtc, DateTimeOffset nowUtc)
    {
        var utc = nowUtc.ToUniversalTime();
        var at = InMonth(utc.Year, utc.Month);
        if (at > utc)
        {
            var previous = new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(-1);
            at = InMonth(previous.Year, previous.Month);
        }
        return at >= firstDueUtc ? at : firstDueUtc;
    }
    private static DateTimeOffset InMonth(int year, int month)
    {
        var at = new DateTimeOffset(year,month,DateTime.DaysInMonth(year,month),2,0,0,TimeSpan.Zero);
        while (at.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) at=at.AddDays(-1);
        return at;
    }
}
