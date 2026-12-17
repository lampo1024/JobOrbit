using Xunit;

namespace JobOrbit.Tests;

/// <summary>使用调度器测试时钟校验预览和补跑的边界，确保只读查询不能放宽实际执行限制。</summary>
public sealed partial class SchedulerTests
{
    /// <summary>每五分钟一次的规则在 14 天闭区间内有 4033 个计划点，允许查看但不能提前执行。</summary>
    /// <returns>验证计数、返回上限、未来时刻保护和预览无副作用。</returns>
    [Fact]
    public async Task BackfillPreviewIncludesFutureWithoutAcceptingIt()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var job = await engine.RegisterAsync(Job("preview-future"));
        var rule = await engine.AddTriggerAsync(job.Id, TriggerDefinition.Daily("0 */5 * * * *", "Asia/Shanghai"));
        var from = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.FromHours(8));
        var range = new SlotRange(rule.Id, from, from.AddDays(14), rule.Generation);
        var preview = await engine.PreviewBackfillRangeAsync(job.Id, range);
        Assert.Equal(4033, preview.Count);
        Assert.False(preview.Truncated);
        Assert.False(preview.CanSubmit);
        Assert.Equal(100, preview.Items.Length);
        Assert.Equal(from, preview.Items[0]);
        Assert.Equal(from.AddMinutes(495), preview.Items[^1]);
        var single = range with { ToUtc = from };
        Assert.False((await engine.PreviewBackfillRangeAsync(job.Id, single)).CanSubmit);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RunPlanAsync(job.Id, new(Guid.NewGuid(), Range: single)));
        Assert.Empty(await engine.GetHistoryAsync(job.Id));
        Assert.Equal(rule, Assert.Single(await engine.ListTriggersAsync(job.Id)));
    }

    /// <summary>历史计划按闭区间预览，超限时必须缩小范围，服务端不能悄悄截断并提交。</summary>
    /// <returns>验证预览采样上限、固定频率相位、旧接口兼容、版本和时间校验。</returns>
    [Fact]
    public async Task BackfillPreviewSeparatesCountingFromAdmission()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var job = await engine.RegisterAsync(Job("preview-rate"));
        var rule = await engine.AddTriggerAsync(job.Id, TriggerDefinition.Rate(1));
        var range = new SlotRange(rule.Id, Start.AddSeconds(-99), Start, rule.Generation);
        var preview = await engine.PreviewBackfillRangeAsync(job.Id, range);
        Assert.True(preview.CanSubmit);
        Assert.Equal(100, preview.Count);
        Assert.Equal(await engine.PreviewBackfillAsync(job.Id, range), preview.Items);
        var tooMany = range with { FromUtc = Start.AddSeconds(-100) };
        var over = await engine.PreviewBackfillRangeAsync(job.Id, tooMany);
        Assert.Equal(101, over.Count);
        Assert.False(over.CanSubmit);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RunPlanAsync(job.Id, new(Guid.NewGuid(), Range: tooMany)));
        var dense = await engine.PreviewBackfillRangeAsync(job.Id, range with { FromUtc = Start.AddDays(-31) });
        Assert.True(dense.Truncated);
        Assert.Equal(10000, dense.Count);
        Assert.Equal(100, dense.Items.Length);
        foreach (var invalid in new[] { range with { Version = rule.Generation + 1 },
            range with { FromUtc = Start.AddDays(-32) }, range with { FromUtc = Start.AddSeconds(1) } })
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.PreviewBackfillRangeAsync(job.Id, invalid));
        Assert.Empty(await engine.GetHistoryAsync(job.Id));
    }
}
