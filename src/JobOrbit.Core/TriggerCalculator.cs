using System.Text.Json;
using System.Text.RegularExpressions;
using Cronos;

namespace JobOrbit;

internal sealed partial class TriggerCalculator(IEnumerable<ICustomTriggerRule> customRules)
{
    private readonly Dictionary<string, ICustomTriggerRule> _custom = customRules.ToDictionary(x => x.Key, StringComparer.Ordinal);
    /// <summary>巡检只查启动时固定的规则索引，不在预览时调用扩展代码。</summary>
    /// <param name="key">已保存的自定义规则标识。</param><returns>当前部署是否提供此规则。</returns>
    internal bool HasCustomRule(string key) => _custom.ContainsKey(key);
    // 按触发器保存解析结果；配置修改时覆盖，不因历史配置不断增长。
    private readonly Dictionary<Guid, (TriggerDefinition Definition, CronExpression Cron, TimeZoneInfo Zone)> _cron = new();

    public static void ValidateKey(string? key, string field)
    {
        if (key is null || !Regex.IsMatch(key, "\\A[A-Za-z0-9_.:-]{1,128}\\z"))
            throw new SchedulerValidationException($"{field} 必须是 1~128 位字母、数字或 _.:-。");
    }
    public static void ValidateJson(string? value)
    {
        if (value is null) return;
        if (value.Length > 65536) throw new SchedulerValidationException("JSON 最大 65536 字符。");
        try { using var doc = JsonDocument.Parse(value); }
        catch (JsonException ex) { throw new SchedulerValidationException(ex.Message); }
    }
    public TriggerDefinition Validate(TriggerDefinition d)
    {
        if (d is null) throw new SchedulerValidationException("Trigger definition required.");
        if (d.StartAtUtc is { } start && (start.Year < 2000 || start.Year > 9980)) throw new SchedulerValidationException("StartAtUtc year must be 2000~9980.");
        if (!Enum.IsDefined(d.Kind) || !Enum.IsDefined(d.Misfire) || d.CatchUpLimit is < 1 or > 1000)
            throw new SchedulerValidationException("Invalid trigger options.");
        if ((d.Kind is TriggerKind.FixedRate or TriggerKind.FixedDelay) && (d.IntervalSeconds is < 1 or > 315360000))
            throw new SchedulerValidationException("IntervalSeconds must be 1~315360000.");
        if (d.Kind == TriggerKind.Once && d.StartAtUtc is null) throw new SchedulerValidationException("Once requires StartAtUtc.");
        if (d.Kind is TriggerKind.Event or TriggerKind.AfterSuccess) ValidateKey(d.EventKey, "EventKey/SourceJobKey");
        if (d.Kind == TriggerKind.Custom)
        {
            ValidateKey(d.CustomKey, "CustomKey");
            if (!_custom.ContainsKey(d.CustomKey!)) throw new SchedulerValidationException("Unknown custom trigger.");
            ValidateJson(d.CustomConfigJson);
        }
        if (d.Kind == TriggerKind.Cron) _ = ParseCron(d);
        if (d.EndAtUtc is { Year: < 2000 or > 9980 } || d.EndAtUtc <= d.StartAtUtc || d.MaxFires < 0 || d.Name?.Length > 100)
            throw new SchedulerValidationException("请检查触发器名称、起止时间与次数限制。");
        if (d.Calendar is { } c && (string.IsNullOrWhiteSpace(d.TimeZoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(d.TimeZoneId, out _) ||
            c.Open.HasValue != c.Close.HasValue || c.Open.HasValue && c.Open == c.Close ||
            c.Holidays?.Length > 366 || c.ExtraWorkdays?.Length > 366 || c.Excluded?.Length > 366))
            throw new SchedulerValidationException("请检查日历时区、窗口起止时间与日期数量。");
        return d with { StartAtUtc = d.StartAtUtc?.ToUniversalTime(), EndAtUtc = d.EndAtUtc?.ToUniversalTime() };
    }
    /// <summary>让管理端预览和正式调度使用相同的 Cronos 格式、时区及校验规则。</summary>
    /// <param name="d">包含 Cron 规则和调度时区的触发器定义。</param>
    /// <returns>解析完成的规则和对应的时区。</returns>
    internal static (CronExpression, TimeZoneInfo) ParseCron(TriggerDefinition d)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(d.Cron) || string.IsNullOrWhiteSpace(d.TimeZoneId)) throw new ArgumentException("Cron/time zone required.");
            var count = d.Cron.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            return (CronExpression.Parse(d.Cron, count == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard),
                TimeZoneInfo.FindSystemTimeZoneById(d.TimeZoneId));
        }
        catch (Exception ex) when (ex is CronFormatException or ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        { throw new SchedulerValidationException(ex.Message); }
    }
    private (CronExpression, TimeZoneInfo) GetCron(TriggerRecord t)
    {
        if (_cron.TryGetValue(t.Id, out var cached) && cached.Definition == t.Definition) return (cached.Cron, cached.Zone);
        var (cron, zone) = ParseCron(t.Definition);
        _cron[t.Id] = (t.Definition, cron, zone);
        return (cron, zone);
    }
    public void Forget(Guid id) => _cron.Remove(id);

    /// <summary>计算首次查找的排他下界，确保未来的开始时间本身也可以命中。</summary>
    /// <param name="now">调度器的当前时间。</param>
    /// <param name="start">触发器可选的开始时间。</param>
    /// <returns>传给下一次执行时间计算器的起点。</returns>
    internal static DateTimeOffset InitialCursor(DateTimeOffset now, DateTimeOffset? start) =>
        start is { } at && at > now ? at.AddTicks(-1) : now;

    public DateTimeOffset? First(TriggerRecord t, DateTimeOffset now)
    {
        var d = t.Definition;
        return d.Kind switch
        {
            TriggerKind.Once => d.StartAtUtc is { } at && Allowed(d, at) ? at : null,
            TriggerKind.FixedRate or TriggerKind.FixedDelay => Next(t, d.StartAtUtc?.AddSeconds(-d.IntervalSeconds) ?? now),
            TriggerKind.Event or TriggerKind.AfterSuccess => null,
            _ => Next(t, InitialCursor(now, d.StartAtUtc))
        };
    }
    private DateTimeOffset? NextRaw(TriggerRecord t, DateTimeOffset after)
    {
        var d = t.Definition;
        DateTimeOffset? next;
        switch (d.Kind)
        {
            case TriggerKind.Cron:
                var (cron, zone) = GetCron(t); next = cron.GetNextOccurrence(after, zone); break;
            case TriggerKind.FixedRate:
            case TriggerKind.FixedDelay: next = after.AddSeconds(d.IntervalSeconds); break;
            case TriggerKind.Custom: next = _custom[d.CustomKey!].Next(d, after); break;
            default: next = null; break;
        }
        if (next is { } n && n <= after) throw new InvalidOperationException("Trigger Next must advance strictly.");
        return next?.ToUniversalTime();
    }
    private DateTimeOffset LatestRaw(TriggerRecord t, DateTimeOffset first, DateTimeOffset now)
    {
        DateTimeOffset? latest = first;
        switch (t.Definition.Kind)
        {
            case TriggerKind.Cron:
                var (cron, zone) = GetCron(t); latest = cron.GetPreviousOccurrence(now, zone, inclusive: true); break;
            case TriggerKind.FixedRate:
                var interval = checked(t.Definition.IntervalSeconds * TimeSpan.TicksPerSecond);
                latest = first.AddTicks((now.UtcTicks - first.UtcTicks) / interval * interval); break;
            case TriggerKind.Custom: latest = _custom[t.Definition.CustomKey!].Latest(t.Definition, first, now); break;
        }
        if (latest is null || latest < first || latest > now) throw new InvalidOperationException("Invalid latest occurrence.");
        return latest.Value.ToUniversalTime();
    }
}
