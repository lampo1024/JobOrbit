using Xunit;

namespace JobOrbit.Tests;

/// <summary>通过真实调度邮箱验证管理页提交的策略确实影响任务派发、通知和持久化。</summary>
public sealed partial class SchedulerTests
{
    /// <summary>暂停派发不丢队列，恢复后遵循新的并发限制及轮转顺序。</summary>
    /// <returns>两项任务完成后检查并发峰值和派发次序。</returns>
    [Fact]
    public async Task DispatchSwitchPreservesQueueAndAppliesConcurrency()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = await Harness.StartAsync(probe: new Probe((_, ct) => gate.Task.WaitAsync(ct)));
        var engine = (SchedulerEngine)h.S;
        var initial = await engine.SettingsAsync();
        var paused = initial.Policy with { DispatchEnabled = false, ConcurrencyLimit = 1, PriorityEnabled = false };
        await engine.ChangeSettingsAsync(new(0, initial.Effective) { Policy = paused });
        var first = await engine.RegisterAsync(Job("first"));
        var second = await engine.RegisterAsync(Job("second") with { Priority = 9 });
        var a = await engine.TriggerNowAsync(first.Id);
        var b = await engine.TriggerNowAsync(second.Id);
        Assert.Equal(2, (await h.S.GetSnapshotAsync()).Pending);
        Assert.Empty(h.Probe.Calls);
        await engine.ChangeSettingsAsync(new(1, initial.Effective) { Policy = paused with { DispatchEnabled = true } });
        await h.WaitId(a, e => e.Status == ExecutionStatus.Running);
        Assert.Equal(ExecutionStatus.Pending, (await h.S.GetExecutionAsync(b))!.Status);
        gate.SetResult();
        await h.WaitId(b, e => e.IsTerminal);
        Assert.Equal(1, h.Probe.MaxRunning);
    }

    /// <summary>禁用手动执行后仍可查询已受理的幂等请求，定时触发继续工作。</summary>
    /// <returns>普通、批量共用入口及定时任务的执行检查。</returns>
    [Fact]
    public async Task ManualRunGateKeepsRequestIdentityAndSchedules()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var initial = await engine.SettingsAsync();
        var job = await engine.RegisterAsync(Job("manual-gate"), TriggerDefinition.Rate(10));
        var request = Guid.NewGuid();
        var id = await engine.TriggerNowAsync(job.Id, request);
        await h.WaitId(id, e => e.IsTerminal);
        await engine.ChangeSettingsAsync(new(0, initial.Effective) { Policy = initial.Policy with { ManualRunsEnabled = false } });
        Assert.Equal(id, await engine.TriggerNowAsync(job.Id, request));
        Assert.Equal(id, Assert.Single(await engine.RunPlanAsync(job.Id, new(request))));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.TriggerNowAsync(job.Id));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RunPlanAsync(job.Id, new(Guid.NewGuid())));
        h.Clock.Advance(TimeSpan.FromSeconds(11));
        await h.WaitExecution(job.Id, e => e.TriggerId != null && e.Status == ExecutionStatus.Succeeded);
    }

    /// <summary>关闭外发后仍要在站内保留慢任务告警，重启不丢历史，旧客户端不能覆盖新策略。</summary>
    /// <returns>告警、历史上限、恢复默认和权限检查。</returns>
    [Fact]
    public async Task SettingsHistoryIsBoundedAndPolicySurvivesLegacyWrites()
    {
        var store = new MemorySchedulerStore();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var h = await Harness.StartAsync(store, new Probe((_, ct) => gate.Task.WaitAsync(ct))))
        {
            var engine = (SchedulerEngine)h.S;
            var initial = await engine.SettingsAsync();
            var policy = initial.Policy with { NotificationsEnabled = false, SlowExecutionSeconds = 2 };
            await engine.ChangeSettingsAsync(new(0, initial.Effective) { Policy = policy });
            var job = await engine.RegisterAsync(Job("slow"));
            var id = await engine.TriggerNowAsync(job.Id);
            await Eventually(() => Task.FromResult(!h.Probe.Calls.IsEmpty));
            h.Clock.Advance(TimeSpan.FromSeconds(3));
            gate.SetResult();
            await h.WaitId(id, e => e.IsTerminal);
            Assert.True(Assert.Single(h.Alerts.Recent).Muted);
            for (int i = 1; i <= 11; i++)
                await engine.ChangeSettingsAsync(new(i, initial.Effective with { PendingLimit = i }));
        }
        await using var restarted = await Harness.StartAsync(store);
        var restored = (SchedulerEngine)restarted.S;
        var settings = await restored.SettingsAsync();
        Assert.False(settings.Policy.NotificationsEnabled);
        Assert.Equal(10, settings.Revisions.Count);
        Assert.Equal(12, settings.Revisions[0].Version);
        Assert.Equal(3, settings.Revisions[^1].Version);
        var reset = await restored.ChangeSettingsAsync(new(12, Reset: true));
        Assert.Equal(reset.PolicyDefaults, reset.Policy);
        Assert.True(reset.Revisions[0].Reset);
        Assert.False(reset.Overridden);
    }

    /// <summary>修改延迟阈值时，积压分析必须以新阈值判断已在队列中的执行。</summary>
    /// <returns>同一条等待记录修改前后的超期结果。</returns>
    [Fact]
    public async Task RuntimePolicyUpdatesBacklog()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var initial = await engine.SettingsAsync();
        var paused = initial.Policy with { DispatchEnabled = false, AlertDelaySeconds = 8 };
        await engine.ChangeSettingsAsync(new(0, initial.Effective) { Policy = paused });
        var job = await engine.RegisterAsync(Job("waiting"));
        var id = await engine.TriggerNowAsync(job.Id);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty((await engine.QueryHistoryAsync(new(Analysis: "overdue"))).Items);

        await engine.ChangeSettingsAsync(new(1, initial.Effective) { Policy = paused with { AlertDelaySeconds = 3 } });
        Assert.Equal(id, Assert.Single((await engine.QueryHistoryAsync(new(Analysis: "overdue"))).Items).Id);
    }

    /// <summary>检查分组保留容量和批次边界，拒绝请求不能留下版本记录。</summary>
    /// <returns>无副作用的校验断言。</returns>
    [Fact]
    public async Task InvalidPolicyRejectsWholeTransaction()
    {
        await using var h = await Harness.StartAsync(configure: o => o.WorkerGroups.Add("dedicated", new() { ReservedWorkers = 2 }));
        var engine = (SchedulerEngine)h.S;
        var settings = await engine.SettingsAsync();
        var p = settings.Policy;
        foreach (var invalid in new[] { p with { ConcurrencyLimit = 2 }, p with { ConcurrencyLimit = 5 },
            p with { AlertAfterFailures = 0 }, p with { CommandBatchSize = 4097 }, p with { DueBatchSize = 0 },
            p with { AlertCooldownMinutes = 43201 }, p with { AlertQueueThreshold = -1 } })
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeSettingsAsync(
                new(0, settings.Effective with { PendingLimit = 15 }) { Policy = invalid }));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeSettingsAsync(new(0, Reset: true) { Policy = p }));
        Assert.Empty((await engine.SettingsAsync()).Revisions);
        Assert.Equal(0, (await engine.SettingsAsync()).Version);
    }
}
