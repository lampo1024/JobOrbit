using Xunit;

namespace EventScheduler.Tests;

/// <summary>验证管理端预览与 Cronos 调度边界、时区换算及稀疏日期一致。</summary>
public sealed class CronPreviewTests
{
    /// <summary>日期与星期取交集，不能在周末继续执行，也不能把偶数月算进来。</summary>
    [Fact]
    public void CombinedCalendarAndSecondsSkipWeekendAndEvenMonths()
    {
        var now = new DateTimeOffset(2027, 1, 1, 23, 57, 5, TimeSpan.FromHours(8));
        var times = CronPreview.GetNextFive("5 * * 1-2 */2 1,2,3,4,5", "Asia/Shanghai", now.ToUniversalTime());
        Assert.Equal(new[] { "01-01 23:58:05", "01-01 23:59:05", "03-01 00:00:05",
            "03-01 00:01:05", "03-01 00:02:05" }, times.Select(time => time.ToString("MM-dd HH:mm:ss")));
    }

    /// <summary>五段式的未来开始时间可以被命中，闰日预览要跨越多年。</summary>
    [Fact]
    public void LeapDayIncludesFutureStartAndHasNoShortLookaheadLimit()
    {
        var start = new DateTimeOffset(2028, 2, 29, 0, 0, 0, TimeSpan.Zero);
        var times = CronPreview.GetNextFive("0 0 29 2 *", "UTC", start.AddDays(-1), start);
        Assert.Equal(Enumerable.Range(0, 5).Select(i => start.AddYears(i * 4)), times);
    }

    /// <summary>跨越夏令时的计划保留各自的当地偏移，不能简单累加二十四小时。</summary>
    [Fact]
    public void DailyTimeKeepsLocalHourAcrossDaylightSavingChange()
    {
        var now = new DateTimeOffset(2026, 3, 7, 0, 0, 0, TimeSpan.Zero);
        var times = CronPreview.GetNextFive("0 9 * * *", "America/New_York", now);
        Assert.All(times, time => Assert.Equal(9, time.Hour));
        Assert.Equal(TimeSpan.FromHours(-5), times[0].Offset);
        Assert.Equal(TimeSpan.FromHours(-4), times[1].Offset);
    }

    /// <summary>不可能命中的日期要与无效时区区分，不能用虚构日期补足五次。</summary>
    [Fact]
    public void MissingOccurrencesAreDifferentFromInvalidRules()
    {
        Assert.Empty(CronPreview.GetNextFive("0 0 31 2 *", "UTC", DateTimeOffset.UtcNow));
        Assert.Throws<SchedulerValidationException>(() =>
            CronPreview.GetNextFive("0 0 * * *", "Invalid/Zone", DateTimeOffset.UtcNow));
    }
}
