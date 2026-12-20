using System.Text.Json;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>以可控时钟对照真实任务的计划，确保巡检不读取持久化历史或更改调度游标。</summary>
public sealed partial class SchedulerTests
{
    /// <summary>校验一小时边界、窗口前消耗的次数、不同精度时间、条件规则与重复命中。</summary>
    /// <returns>对比巡检前后的规则版本与存储访问次数。</returns>
    [Fact]
    public async Task InspectionPreservesCursorsAndHonorsLimits()
    {
        var store = new CountingStore();
        await using var host = await Harness.StartAsync(store);
        var engine = (SchedulerEngine)host.S;
        var job = await host.S.RegisterAsync(Job("rate") with { PayloadJson = """{"token":"PRIVATE-1234"}""" },
            TriggerDefinition.Rate(30) with { MaxFires = 3 });
        await host.S.AddTriggerAsync(job.Id, TriggerDefinition.Daily("0 * * * * *", "UTC"));
        await host.S.AddTriggerAsync(job.Id, TriggerDefinition.Once(Start.AddMinutes(1).AddMilliseconds(3)));
        await host.S.AddTriggerAsync(job.Id, TriggerDefinition.Once(Start.AddMinutes(61)));
        await host.S.AddTriggerAsync(job.Id, TriggerDefinition.Delay(125));
        await host.S.AddTriggerAsync(job.Id, TriggerDefinition.OnEvent("paid"));
        var before = await host.S.ListTriggersAsync(job.Id);
        var reads = store.Accesses;
        var report = await engine.InspectScheduleAsync();
        Assert.Equal(Start.AddMinutes(1), report.FromUtc);
        Assert.Equal(Start.AddMinutes(61), report.ToUtc);
        Assert.Equal(2, report.ConditionalRules);
        var row = Assert.Single(report.Jobs);
        Assert.False(report.Truncated);
        Assert.Equal(64, row.Seconds.Length);
        Assert.Equal(3, row.Seconds.Count(s => s == 0));
        Assert.Equal(3540, row.Seconds.Last());
        Assert.Equal("1 个时刻重复触发", Assert.Single(row.Findings).Title);
        Assert.DoesNotContain("PRIVATE-1234", JsonSerializer.Serialize(report));
        Assert.Equal(before, await host.S.ListTriggersAsync(job.Id));
        Assert.Empty(host.Probe.Calls);
        Assert.Equal(reads, store.Accesses);
    }

    /// <summary>分组身份看不到其他组的任务和上游状态，已暂停及已删除的任务均不参与试算。</summary>
    /// <returns>验证全局与分组两份报告的差异。</returns>
    [Fact]
    public async Task InspectionDoesNotRevealHiddenDependencies()
    {
        await using var host = await Harness.StartAsync();
        var engine = (SchedulerEngine)host.S;
        var source = await host.S.RegisterAsync(Job("private-source") with { Group = "internal" });
        await host.S.RegisterAsync(Job("visible"), TriggerDefinition.AfterSuccess(source.Definition.Key));
        await host.S.RegisterAsync(Job("private-cron") with { Group = "internal" }, TriggerDefinition.Rate(1));
        await host.S.SetJobStatusAsync(source.Id, JobStatus.Paused);
        var full = await engine.InspectScheduleAsync();
        Assert.Equal(2, full.Jobs.Length);
        Assert.Equal("dependency", Assert.Single(full.Jobs.Single(j => j.Key == "visible").Findings).Code);
        using var scope = SchedulerAccess.Enter(new("auditor", ["default"], ["view"]));
        var limited = await engine.InspectScheduleAsync();
        var visible = Assert.Single(limited.Jobs);
        Assert.Empty(visible.Findings);
        Assert.Empty(visible.Seconds);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(limited));
    }

    /// <summary>模拟新宿主遗漏处理器，验证迁移后的任务仍可诊断且不会执行。</summary>
    /// <returns>验证恢复的快照和建议。</returns>
    [Fact]
    public async Task InspectionIdentifiesMissingHandlersAndInactiveRules()
    {
        await using var store = new MemorySchedulerStore();
        await store.OpenAsync(default);
        var row = new JobRecord(Guid.NewGuid(), 1, new("legacy", "uninstalled"), JobStatus.Active, Start, Start);
        await store.CommitAsync(new(Jobs: [row]), default);
        await store.DisposeAsync();
        await using var host = await Harness.StartAsync(store);
        var suspended = await host.S.RegisterAsync(Job("paused-rule"), TriggerDefinition.Rate(1));
        var trigger = Assert.Single(await host.S.ListTriggersAsync(suspended.Id));
        await host.S.SetTriggerStatusAsync(trigger.Id, TriggerStatus.Paused);
        var report = await ((SchedulerEngine)host.S).InspectScheduleAsync();
        Assert.Contains(report.Jobs.Single(j => j.Id == row.Id).Findings, f => f.Code == "handler");
        var paused = report.Jobs.Single(j => j.Id == suspended.Id);
        Assert.Equal("suspended", Assert.Single(paused.Findings).Code);
        Assert.Empty(paused.Seconds);
    }

    /// <summary>高频计划达到上限时，所有任务均有样本，不能把部分结果当成全量。</summary>
    /// <returns>验证时间有序的推演和截断标记。</returns>
    [Fact]
    public async Task InspectionIsBoundedAndChronological()
    {
        await using var host = await Harness.StartAsync();
        for (var i = 0; i < 30; i++) await host.S.RegisterAsync(Job("busy-" + i), TriggerDefinition.Rate(1));
        var report = await ((SchedulerEngine)host.S).InspectScheduleAsync();
        Assert.True(report.Truncated);
        Assert.All(report.Jobs, row => Assert.InRange(row.Seconds.Length, 3274, 3275));
    }
}
