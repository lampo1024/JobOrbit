using System.Diagnostics;
using System.Text.Json;
using Xunit;

namespace EventScheduler.Tests;

/// <summary>通过现有测试宿主验证任务迁移、版本回滚、执行诊断及调度约束。</summary>
public sealed partial class SchedulerTests
{
    /// <summary>连续回滚保留完整参数与旧版本，不能让过期表单、跨组操作或删除的任务绕过校验。</summary>
    /// <returns>校验配置、操作人、规则和已受理快照的异步测试。</returns>
    [Fact]
    public async Task RollbackAppendsVersionAndPreservesRuntimeState()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        using var actor = SchedulerAccess.Enter(new("甲", ["*"], ["*"]));
        var initial = Job("history") with { Group = "a", Tags = ["客户", "账务"], Owner = "一组", PayloadJson = """{"token":"hidden-value"}""" };
        var job = await engine.RegisterAsync(initial, TriggerDefinition.Rate(60));
        var rule = Assert.Single(await engine.ListTriggersAsync(job.Id));
        var second = initial with { Group = "b", Priority = 9, Owner = "二组", Tags = ["日结"], PayloadJson = "{}" };
        await engine.UpdateJobAsync(job.Id, second);
        var execution = await engine.TriggerNowAsync(job.Id);
        await engine.SetJobStatusAsync(job.Id, JobStatus.Paused);
        var versions = await engine.RevisionsAsync(job.Id, default);
        Assert.Equal(new long?[] { 3, 2, 1 }, versions.Select(v => v.Version));
        Assert.DoesNotContain("hidden-value", JsonSerializer.Serialize(versions));
        using (SchedulerAccess.Enter(new("乙", ["b"], ["edit"])))
        {
            Assert.Equal(2, (await engine.RevisionsAsync(job.Id, default)).Length);
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => engine.RestoreAsync(job.Id, versions[2].Id, 3, default));
        }
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RestoreAsync(job.Id, versions[2].Id, 2, default));
        Assert.Equal(4, await engine.RestoreAsync(job.Id, versions[2].Id, 3, default));
        var current = Assert.Single(await engine.ListJobsAsync());
        Assert.Equal(JobStatus.Paused, current.Status);
        Assert.Equal(initial.PayloadJson, current.Definition.PayloadJson);
        Assert.Equal(initial.Tags.ToArray(), current.Definition.Tags.ToArray());
        Assert.Equal(rule, Assert.Single(await engine.ListTriggersAsync(job.Id)));
        Assert.Equal(second, (await engine.GetExecutionAsync(execution))!.Snapshot);
        Assert.Equal(5, await engine.RestoreAsync(job.Id, versions[1].Id, 4, default));
        var restored = await engine.RevisionsAsync(job.Id, default);
        Assert.Equal(5, restored.Length);
        Assert.Equal("回滚自 v2", restored[0].Action);
        Assert.Equal("甲", restored[0].Actor);
        Assert.Equal("二组", restored[0].Definition.Owner);
        await engine.SetJobStatusAsync(job.Id, JobStatus.Deleted);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RestoreAsync(job.Id, versions[1].Id, 6, default));
    }

    /// <summary>批量校验失败时不写入，成功时允许前向依赖，恢复回收站任务时必须重新核验依赖。</summary>
    /// <returns>检查整批原子性及恢复后的暂停状态。</returns>
    [Fact]
    public async Task ImportValidatesWholeGraphAndRecoverStaysPaused()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var a = new JobTemplate(Job("a") with { Owner = "组长", Tags = ["核心"], PayloadJson = """{"password":"hidden-value"}""" }, [TriggerDefinition.AfterSuccess("b")]);
        var b = new JobTemplate(Job("b"), [TriggerDefinition.Rate(60)]);
        var bad = await engine.ImportJobsAsync(new(1, [a, b with { Triggers = [TriggerDefinition.AfterSuccess("a")] },
            new(Job("missing") with { HandlerKey = "unknown" }, []), new(Job("invalid"), [TriggerDefinition.Rate(0)])]), false);
        Assert.Equal(3, bad.Errors.Length);
        Assert.Empty(await engine.ListJobsAsync());
        var valid = new JobPackage(1, [a, b]);
        Assert.Empty((await engine.ImportJobsAsync(valid)).Errors);
        Assert.Empty(await engine.ListJobsAsync());
        Assert.True((await engine.ImportJobsAsync(valid, false)).Imported);
        Assert.False((await engine.ImportJobsAsync(valid, false)).Imported);
        var jobs = await engine.ListJobsAsync();
        Assert.All(jobs, job => Assert.Equal(JobStatus.Paused, job.Status));
        var export = await engine.ExportJobsAsync(jobs.Select(j => j.Id).ToArray());
        Assert.DoesNotContain("hidden-value", JsonSerializer.Serialize(export));
        Assert.Equal("b", export.Jobs[0].Triggers[0].EventKey);
        Assert.Equal("组长", export.Jobs[0].Definition.Owner);
        await engine.SetTriggerStatusAsync((await engine.ListTriggersAsync(jobs[0].Id))[0].Id, TriggerStatus.Active);
        await engine.SetJobStatusesAsync(jobs.Select(j => j.Id).ToArray(), JobStatus.Deleted);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RecoverJobAsync(jobs[0].Id, 2));
        await engine.RecoverJobAsync(jobs[1].Id, 2);
        var recovered = await engine.RecoverJobAsync(jobs[0].Id, 2);
        Assert.Equal(JobStatus.Paused, recovered.Status);
        Assert.Equal(TriggerStatus.Paused, Assert.Single(await engine.ListTriggersAsync(recovered.Id)).Status);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RegisterAsync(Job("bad-tags") with { Tags = ["dup","DUP"] }));
    }

    /// <summary>校验采样链路、脱敏堆栈和重试时刻，排队不应包含退避休眠。</summary>
    /// <returns>两次尝试的时间和脱敏断言。</returns>
    [Fact]
    public async Task AttemptsCaptureRealQueueTimesAndSampledTrace()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SchedulerTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        var probe = new Probe((ctx, _) => ctx.Attempt == 1 ? throw new InvalidOperationException("password=hidden-value") : Task.CompletedTask);
        await using var h = await Harness.StartAsync(probe: probe);
        var job = await h.S.RegisterAsync(Job("traced", retry: new(2, 5, 5, 0)));
        var id = await h.S.TriggerNowAsync(job.Id);
        await h.WaitId(id, e => e.Status == ExecutionStatus.RetryWaiting);
        h.Clock.Advance(TimeSpan.FromSeconds(8));
        var done = await h.WaitId(id, e => e.IsTerminal);
        var first = done.Attempts[0];
        Assert.Equal(32, first.TraceId?.Length);
        Assert.NotNull(first.StackTrace);
        Assert.DoesNotContain("hidden-value", JsonSerializer.Serialize(first));
        Assert.Equal(Start.AddSeconds(5), done.Attempts[1].PlannedAtUtc);
        Assert.Equal(done.Attempts[1].StartedAtUtc, done.Attempts[1].EnqueuedAtUtc);
    }

    /// <summary>处于同一窗口的高优先级先行，持续积压时低优先级有界让行。</summary>
    /// <returns>按实际 Worker 开始顺序断言。</returns>
    [Fact]
    public async Task PriorityHasBoundedOvertaking()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe((ctx, ct) => ctx.JobKey == "hold" ? gate.Task.WaitAsync(ct) : Task.CompletedTask);
        await using var h = await Harness.StartAsync(probe: probe, configure: o => o.MaxWorkers = 1);
        var hold = await h.S.RegisterAsync(Job("hold"));
        var low = await h.S.RegisterAsync(Job("low"));
        var high = await h.S.RegisterAsync(Job("high") with { Priority = 10 });
        await h.S.TriggerNowAsync(hold.Id);
        await Eventually(() => Task.FromResult(probe.Calls.Count == 1));
        var id = await h.S.TriggerNowAsync(low.Id);
        for (var i = 0; i < 40; i++) await h.S.TriggerNowAsync(high.Id);
        gate.SetResult();
        await h.WaitId(id, e => e.IsTerminal);
        var keys = probe.Calls.Select(c => c.JobKey).ToList();
        Assert.Equal("high", keys[1]);
        Assert.InRange(keys.IndexOf("low"), 2, 33);
        var export = await ((SchedulerEngine)h.S).ExportHistoryAsync(new(JobId: high.Id, Page: 3, PageSize: 1));
        Assert.Equal(40, export.Length);
        Assert.Equal(40, export.Select(e => e.ExecutionId).Distinct().Count());
    }

    /// <summary>慢组达到组上限且共享槽已满时，预留槽仍可派发其他组。</summary>
    /// <returns>检查跨任务共享配额和派发唤醒。</returns>
    [Fact]
    public async Task GroupLimitsAndReservedWorkersStayIndependent()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe((ctx, ct) => ctx.JobKey == "fast" ? Task.CompletedTask : gate.Task.WaitAsync(ct));
        await using var h = await Harness.StartAsync(probe: probe, configure: o =>
        {
            o.MaxWorkers = 3;
            o.WorkerGroups["slow"] = new() { MaxConcurrency = 1 };
            o.WorkerGroups["fast"] = new() { ReservedWorkers = 1 };
        });
        foreach (var key in new[] { "slow1", "slow2", "shared1", "shared2", "fast" })
        {
            var job = await h.S.RegisterAsync(Job(key) with { Group = key.TrimEnd('1','2') });
            await h.S.TriggerNowAsync(job.Id);
        }
        await Eventually(() => Task.FromResult(probe.Calls.Count >= 3));
        Assert.Equal(new[] { "fast", "shared1", "slow1" }, probe.Calls.Select(c => c.JobKey).Order());
        gate.SetResult();
        await Eventually(() => Task.FromResult(probe.Calls.Count == 5));
    }

    /// <summary>限速窗口到期自行唤醒，补跑同样受限。</summary>
    /// <returns>使用可控时钟验证滑动窗口边界。</returns>
    [Fact]
    public async Task DispatchRateWakesQueuedBackfills()
    {
        await using var h = await Harness.StartAsync(configure: o => o.DispatchesPerSecond = 1);
        var job = await h.S.RegisterAsync(Job("rate"));
        var ids = await ((SchedulerEngine)h.S).RunPlanAsync(job.Id, new(Guid.NewGuid(), FromDate: new(2025,1,1), ToDate: new(2025,1,2)));
        await h.WaitId(ids[0], e => e.IsTerminal);
        h.Clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Single(h.Probe.Calls);
        h.Clock.Advance(TimeSpan.FromMilliseconds(1));
        await Eventually(() => Task.FromResult(h.Probe.Calls.Count == 2));
    }

    /// <summary>宽限期先拒收，再允许已受理的执行正常结束；超时未完成的任务重启时按中断恢复。</summary>
    /// <param name="timeout">是否模拟宽限期耗尽。</param><returns>重开持久化快照后的结果断言。</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DrainHonorsDeadlineAndRecovery(bool timeout)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe((_, ct) => gate.Task.WaitAsync(ct));
        var store = new MemorySchedulerStore();
        Guid id;
        await using (var h = await Harness.StartAsync(store, probe, o => o.DrainTimeoutSeconds = 3))
        {
            var job = await h.S.RegisterAsync(Job("long-run"));
            id = await h.S.TriggerNowAsync(job.Id);
            await Eventually(() => Task.FromResult(probe.Calls.Count == 1));
            var stop = ((SchedulerEngine)h.S).StopAsync(default);
            await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.TriggerNowAsync(job.Id));
            if (timeout) h.Clock.Advance(TimeSpan.FromSeconds(4));
            else gate.SetResult();
            await stop.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await using var restarted = await Harness.StartAsync(store);
        var result = await restarted.WaitId(id, e => e.IsTerminal);
        Assert.Equal(timeout ? 2 : 1, result.Attempt);
        Assert.Equal(timeout ? AttemptOutcome.Interrupted : AttemptOutcome.Succeeded, result.Attempts[0].Outcome);
    }
}
