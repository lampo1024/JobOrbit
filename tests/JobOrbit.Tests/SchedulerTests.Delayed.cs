using JobOrbit.Persistence.MySql;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>使用 Harness 的虚拟时钟验证延迟执行与其他调度路径共享的状态转换。</summary>
public sealed partial class SchedulerTests
{
    /// <summary>同一任务的两笔订单和一次性规则各占一行，周期规则、已取消及已派发记录不占位。</summary>
    /// <returns>验证计划标识、时钟和原始截止时间，以及任务迁组时的权限边界。</returns>
    [Fact]
    public async Task DelayedPlansFollowReservationsAndOneTimeRulesOnly()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var job = await h.S.RegisterAsync(Job("checkout"), TriggerDefinition.Rate(600));
        var once = await h.S.AddTriggerAsync(job.Id, TriggerDefinition.Once(Start.AddMinutes(2)));
        var request = Guid.NewGuid();
        var first = await h.S.ScheduleAtAsync<ProbeJob>(Start.AddMinutes(1), requestId: request, jobKey: "checkout");
        var other = await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromHours(1));
        var index = await engine.DelayedPlansAsync();
        Assert.Equal(Start, index.NowUtc);
        Assert.Equal(3, index.Items.Length);
        var check = Assert.Single(index.Items, p => p.Id == first);
        Assert.Equal("scheduled", check.Source);
        Assert.Equal(request, check.RequestId);
        Assert.Equal(Start.AddMinutes(1), check.ScheduledAtUtc);
        await h.S.CancelExecutionAsync(other);
        await h.S.SetTriggerStatusAsync(once.Id, TriggerStatus.Paused);
        var plans = (await engine.DelayedPlansAsync()).Items;
        Assert.Equal(2, plans.Length);
        Assert.True(Assert.Single(plans, p => p.Source == "once").Paused);
        await h.S.UpdateJobAsync(job.Id, job.Definition with { Group = "east" });
        using (SchedulerAccess.Enter(new("old", ["default"], ["view"])))
            Assert.Empty((await engine.DelayedPlansAsync()).Items);
        using (SchedulerAccess.Enter(new("new", ["east"], ["view"])))
            Assert.Equal(once.Id, Assert.Single((await engine.DelayedPlansAsync()).Items).Id);
        await h.S.SetTriggerStatusAsync(once.Id, TriggerStatus.Active);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        await h.WaitId(first, e => e.IsTerminal);
        Assert.Equal(once.Id, Assert.Single((await engine.DelayedPlansAsync()).Items).Id);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        await h.WaitExecution(job.Id, e => e.TriggerId == once.Id && e.IsTerminal);
        Assert.Empty((await engine.DelayedPlansAsync()).Items);
    }

    /// <summary>重投、任务修改或到期后的时间推进都不能产生第二次执行。</summary>
    /// <returns>验证等待状态、任务快照及派发时间的异步测试。</returns>
    [Fact]
    public async Task DelayedRunUsesOriginalDeadlineAndTemporaryPayloadOnce()
    {
        await using var h = await Harness.StartAsync();
        var job = await h.S.RegisterAsync(Job("delayed") with { PayloadJson = "1" });
        var request = Guid.NewGuid();
        var id = await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromMinutes(5), request, "2");
        var snapshot = await h.S.GetSnapshotAsync();
        Assert.Equal(1, snapshot.Delayed);
        Assert.Equal(0, snapshot.Pending + snapshot.Running + snapshot.RetryWaiting + snapshot.Triggers);
        Assert.Equal(Start.AddMinutes(5), snapshot.NextWakeAtUtc);
        var engine = (SchedulerEngine)h.S;
        var row = Assert.Single((await engine.QueryHistoryAsync(new(Status: ExecutionStatus.Delayed, View: "active"))).Items);
        Assert.Equal(id, row.Id);
        Assert.Null(row.EnqueuedAtUtc);
        Assert.Equal(300, row.DelaySeconds);
        Assert.Equal("1", Assert.Single(await h.S.ListJobsAsync()).Definition.PayloadJson);
        await h.S.UpdateJobAsync(job.Id, job.Definition with { PayloadJson = "3" });
        h.Clock.Advance(TimeSpan.FromSeconds(299));
        Assert.Equal(id, await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromHours(1), request));
        Assert.Empty(h.Probe.Calls);
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        var done = await h.WaitId(id, e => e.IsTerminal);
        Assert.Equal(ExecutionStatus.Succeeded, done.Status);
        Assert.Equal(Start.AddMinutes(5), done.StartedAtUtc);
        Assert.Equal(done.ScheduledAtUtc, Assert.Single(done.Attempts).EnqueuedAtUtc);
        h.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(id, await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromSeconds(5), request));
        Assert.Equal(0, (await h.S.GetSnapshotAsync()).Delayed);
        Assert.Equal("2", Assert.Single(h.Probe.Calls).PayloadJson);
    }

    /// <summary>禁止无效时长、无效参数、手动执行关闭及超容量时偷偷创建新预约。</summary>
    /// <returns>验证输入边界、队列容量及取消后旧闹钟失效。</returns>
    [Fact]
    public async Task DelayedRunValidatesAndReleasesCapacityOnCancel()
    {
        await using var h = await Harness.StartAsync(configure: o => o.PendingLimit = 1);
        var job = await h.S.RegisterAsync(Job("delay-limits"));
        foreach (var delay in new[] { TimeSpan.Zero, TimeSpan.FromSeconds(-1), TimeSpan.FromMilliseconds(1500), TimeSpan.MaxValue })
            await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.TriggerAfterAsync(job.Id, delay));
        var hour = TimeSpan.FromHours(1);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.TriggerAfterAsync(job.Id, hour, Guid.Empty));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.TriggerAfterAsync(job.Id, hour, payloadJson: "{"));
        var id = await h.S.TriggerAfterAsync(job.Id, hour);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.TriggerAfterAsync(job.Id, hour));
        Assert.Equal(ExecutionStatus.Cancelled, (await h.S.CancelExecutionAsync(id)).Status);
        Assert.Null((await h.S.GetSnapshotAsync()).NextWakeAtUtc);
        var next = await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromDays(3650));
        await h.S.CancelExecutionAsync(next);
        h.Clock.Advance(TimeSpan.FromDays(3651));
        Assert.Equal(0, (await h.S.GetSnapshotAsync()).Delayed);
        Assert.Empty(h.Probe.Calls);
        await using var disabled = await Harness.StartAsync(configure: o => o.ManualRunsEnabled = false);
        var other = await disabled.S.RegisterAsync(Job("disabled"));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => disabled.S.TriggerAfterAsync(other.Id, hour));
    }

    /// <summary>等待期间不影响同任务的普通请求，到期时才决定跳过或替换。</summary>
    /// <param name="policy">被验证的并发策略。</param><returns>验证旧实例和预约实例各自的终态。</returns>
    [Theory]
    [InlineData(ConcurrencyPolicy.SkipIfRunning)]
    [InlineData(ConcurrencyPolicy.ReplaceRunning)]
    public async Task DelayedRunChecksConcurrencyOnlyAtDeadline(ConcurrencyPolicy policy)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = await Harness.StartAsync(probe: new Probe((ctx, ct) =>
            ctx.PayloadJson == null ? gate.Task.WaitAsync(ct) : Task.CompletedTask));
        try
        {
            var job = await h.S.RegisterAsync(Job("delay-busy", policy));
            var future = await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromHours(1), payloadJson: "1");
            var running = await h.S.TriggerNowAsync(job.Id);
            await h.WaitId(running, e => e.Status == ExecutionStatus.Running);
            var next = await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromSeconds(1), payloadJson: "2");
            Assert.False((await h.S.GetExecutionAsync(running))!.CancelRequested);
            Assert.Equal(ExecutionStatus.Delayed, (await h.S.GetExecutionAsync(next))!.Status);
            h.Clock.Advance(TimeSpan.FromSeconds(1));
            var result = await h.WaitId(next, e => e.IsTerminal);
            var replace = policy == ConcurrencyPolicy.ReplaceRunning;
            Assert.Equal(replace ? ExecutionStatus.Succeeded : ExecutionStatus.Skipped, result.Status);
            gate.TrySetResult();
            Assert.Equal(replace ? ExecutionStatus.Cancelled : ExecutionStatus.Succeeded,
                (await h.WaitId(running, e => e.IsTerminal)).Status);
            Assert.Equal(ExecutionStatus.Delayed, (await h.S.GetExecutionAsync(future))!.Status);
        }
        finally { gate.TrySetResult(); }
    }

    /// <summary>到期时不能执行已暂停或移入回收站的任务。</summary>
    /// <param name="status">到期前设置的任务状态。</param><returns>验证跳过记录可追溯且未派发。</returns>
    [Theory]
    [InlineData(JobStatus.Paused)]
    [InlineData(JobStatus.Deleted)]
    public async Task DelayedRunSkipsInactiveJobs(JobStatus status)
    {
        await using var h = await Harness.StartAsync();
        var job = await h.S.RegisterAsync(Job("delay-inactive"));
        var id = await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromDays(1));
        await h.S.SetJobStatusAsync(job.Id, status);
        h.Clock.Advance(TimeSpan.FromDays(1));
        var skipped = await h.WaitId(id, e => e.IsTerminal);
        Assert.Equal(ExecutionStatus.Skipped, skipped.Status);
        Assert.NotNull(skipped.Error);
        Assert.Empty(h.Probe.Calls);
    }

    /// <summary>首次等待与失败退避共享实例，但两个计时相互独立。</summary>
    /// <returns>验证重试从首次失败起算且不重复应用原始延迟。</returns>
    [Fact]
    public async Task DelayedRunRetriesFromFailedAttempt()
    {
        await using var h = await Harness.StartAsync(probe: new Probe((ctx, _) =>
            ctx.Attempt == 1 ? Task.FromException(new InvalidOperationException("first")) : Task.CompletedTask));
        var job = await h.S.RegisterAsync(Job("delay-retry", retry: new(2, 5, 60, 0)));
        var id = await h.S.TriggerAfterAsync(job.Id, TimeSpan.FromMinutes(1));
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var retry = await h.WaitId(id, e => e.Status == ExecutionStatus.RetryWaiting);
        Assert.Equal(Start.AddSeconds(65), retry.NextRetryAtUtc);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        var done = await h.WaitId(id, e => e.IsTerminal);
        Assert.Equal(ExecutionStatus.Succeeded, done.Status);
        Assert.Equal(2, done.Attempt);
    }

    /// <summary>停机期间到期的预约立即转入待派发，但必须服从全局暂停开关。</summary>
    /// <returns>验证恢复派发后只运行一次，保留原始计划时间且正确区分排队耗时。</returns>
    [Fact]
    public async Task OverdueDelayedRunRestoresToPausedDispatchQueue()
    {
        var store = new MemorySchedulerStore();
        await store.OpenAsync(default);
        var job = new JobRecord(Guid.NewGuid(), 1, Job("delay-overdue"), JobStatus.Active, Start.AddHours(-2), Start.AddHours(-2));
        var due = Start.AddHours(-1);
        var row = new ExecutionRecord(Guid.NewGuid(), job.Id, null, 1, "test-overdue", job.Definition,
            due, due.AddHours(-1), ExecutionStatus.Delayed, Attempts: []) { DelaySeconds = 3600, AttemptDueAtUtc = due };
        await store.CommitAsync(new(Jobs: [job], Executions: [row]), default);
        await store.DisposeAsync();
        await using var h = await Harness.StartAsync(store, configure: o => o.DispatchEnabled = false);
        var engine = (SchedulerEngine)h.S;
        var waiting = await h.WaitId(row.Id, e => e.Status == ExecutionStatus.Pending);
        Assert.Equal(Start, waiting.EnqueuedAtUtc);
        Assert.Equal(due, waiting.ScheduledAtUtc);
        Assert.Empty(h.Probe.Calls);
        var settings = await engine.SettingsAsync();
        await engine.ChangeSettingsAsync(new(0, settings.Effective) { Policy = settings.Policy with { DispatchEnabled = true } });
        var done = await h.WaitId(row.Id, e => e.IsTerminal);
        Assert.Equal(due, Assert.Single(done.Attempts).PlannedAtUtc);
        Assert.Equal(row.Id, Assert.Single(h.Probe.Calls).ExecutionId);
    }

    /// <summary>真实存储重新打开后从原绝对期限恢复，即使错过截止时刻也只激活一次。</summary>
    /// <returns>验证 MySQL 非终态索引、延迟字段与幂等键持久化。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task MySqlRestoresDelayedRunWithoutRescheduling()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL") ?? throw new InvalidOperationException("Set ES_TEST_MYSQL.");
        var request = Guid.NewGuid();
        Guid id, jobId;
        await using (var first = await Harness.StartAsync(store: new MySqlSchedulerStore(connection)))
        {
            jobId = (await first.S.RegisterAsync(Job("delay-" + Guid.NewGuid().ToString("N")))).Id;
            id = await first.S.TriggerAfterAsync(jobId, TimeSpan.FromHours(2), request, "42");
        }
        await using var h = await Harness.StartAsync(store: new MySqlSchedulerStore(connection));
        var row = Assert.Single((await ((SchedulerEngine)h.S).QueryHistoryAsync(new(JobId: jobId, Status: ExecutionStatus.Delayed, View: "active"))).Items);
        Assert.Equal(Start.AddHours(2), row.ScheduledAtUtc);
        Assert.Equal(7200, row.DelaySeconds);
        h.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(ExecutionStatus.Succeeded, (await h.WaitId(id, e => e.IsTerminal)).Status);
        Assert.Equal(id, await h.S.TriggerAfterAsync(jobId, TimeSpan.FromSeconds(5), request));
        Assert.Equal("42", Assert.Single(h.Probe.Calls, c => c.ExecutionId == id).PayloadJson);
    }
}
