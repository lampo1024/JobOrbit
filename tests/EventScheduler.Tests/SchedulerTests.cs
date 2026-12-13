using System.Collections.Concurrent;
using EventScheduler;
using EventScheduler.Persistence.MySql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace EventScheduler.Tests;

public sealed partial class SchedulerTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 17, 59, 0, TimeSpan.Zero);
    private static JobDefinition Job(string key, ConcurrencyPolicy policy = ConcurrencyPolicy.DisallowConcurrent,
        RetryPolicy? retry = null, int timeout = 3600) => new(key, "test", Concurrency: policy, Retry: retry, TimeoutSeconds: timeout);

    [Fact]
    public async Task EarlierTaskInterruptsLongWait()
    {
        await using var h = await Harness.StartAsync();
        await h.S.RegisterAsync(Job("late"), TriggerDefinition.Once(Start.AddHours(2)));
        var early = await h.S.RegisterAsync(Job("early"), TriggerDefinition.Once(Start.AddMinutes(1)));
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var execution = await h.WaitExecution(early.Id, e => e.Status == ExecutionStatus.Succeeded);
        Assert.Equal(Start.AddMinutes(1), execution.ScheduledAtUtc);
        Assert.Single(h.Probe.Calls);
        Assert.Equal(Start.AddHours(2), (await h.S.GetSnapshotAsync()).NextWakeAtUtc);
    }

    [Fact]
    public async Task IdleTimeDoesNotReadOrWriteStore()
    {
        var store = new CountingStore();
        await using var h = await Harness.StartAsync(store: store);
        await h.S.RegisterAsync(Job("late"), TriggerDefinition.Once(Start.AddDays(1)));
        var count = store.Accesses;
        for (var i = 0; i < 3; i++)
        {
            h.Clock.Advance(TimeSpan.FromHours(1));
            await Task.Delay(10); // 仅测试中让虚拟计时器 continuation 执行。
            await h.S.GetSnapshotAsync();
        }
        Assert.Equal(count, store.Accesses);
        Assert.Empty(h.Probe.Calls);
    }

    [Fact]
    public async Task CronUsesChinaTimeAndUpdateInvalidatesOldHeapEntry()
    {
        await using var h = await Harness.StartAsync();
        var job = await h.S.RegisterAsync(Job("cron"), TriggerDefinition.Daily("0 0 2 * * *"));
        var trigger = Assert.Single(await h.S.ListTriggersAsync(job.Id));
        Assert.Equal(Start.AddMinutes(1), trigger.NextAtUtc);
        await h.S.UpdateTriggerAsync(trigger.Id, TriggerDefinition.Daily("0 0 3 * * *"));
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(await h.S.GetHistoryAsync(job.Id));
        h.Clock.Advance(TimeSpan.FromHours(1));
        var e = await h.WaitExecution(job.Id, x => x.Status == ExecutionStatus.Succeeded);
        Assert.Equal(Start.AddMinutes(61), e.ScheduledAtUtc);
    }

    [Theory]
    [InlineData(MisfirePolicy.Skip, 1, 0)]
    [InlineData(MisfirePolicy.FireOnce, 1, 1)]
    [InlineData(MisfirePolicy.FireLatest, 1, 1)]
    [InlineData(MisfirePolicy.FireAll, 5, 5)]
    [InlineData(MisfirePolicy.FireLimited, 2, 2)]
    public async Task MisfireStrategies(MisfirePolicy policy, int records, int executed)
    {
        await using var h = await Harness.StartAsync(configure: o => o.MisfireThreshold = TimeSpan.Zero);
        var j = await h.S.RegisterAsync(Job("misfire"), TriggerDefinition.Rate(60) with { Misfire = policy, CatchUpLimit = 2 });
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await Eventually(async () =>
        {
            var list = await h.S.GetHistoryAsync(j.Id);
            return list.Count == records && list.All(x => x.IsTerminal);
        });
        var history = await h.S.GetHistoryAsync(j.Id);
        Assert.Equal(executed, history.Count(x => x.Status == ExecutionStatus.Succeeded));
        if (policy == MisfirePolicy.FireLatest) Assert.Equal(Start.AddMinutes(5), history[0].ScheduledAtUtc);
        Assert.Equal(Start.AddMinutes(6), Assert.Single(await h.S.ListTriggersAsync(j.Id)).NextAtUtc);
    }

    [Fact]
    public async Task PauseResumeAndIdempotentManualTrigger()
    {
        await using var h = await Harness.StartAsync();
        var job = await h.S.RegisterAsync(Job("paused"), TriggerDefinition.Once(Start.AddMinutes(1)));
        await h.S.SetJobStatusAsync(job.Id, JobStatus.Paused);
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Empty(await h.S.GetHistoryAsync(job.Id));
        await h.S.SetJobStatusAsync(job.Id, JobStatus.Active);
        await h.WaitExecution(job.Id, e => e.Status == ExecutionStatus.Succeeded);
        var requestId = Guid.NewGuid();
        var e1 = await h.S.TriggerNowAsync(job.Id, requestId);
        var e2 = await h.S.TriggerNowAsync(job.Id, requestId);
        Assert.Equal(e1, e2);
        await h.WaitId(e1, e => e.IsTerminal);
        Assert.Equal(2, (await h.S.GetHistoryAsync(job.Id)).Count);
    }

    [Fact]
    public async Task EventDedupAcrossRepeatedDelivery()
    {
        await using var h = await Harness.StartAsync();
        var job = await h.S.RegisterAsync(Job("events"), TriggerDefinition.OnEvent("sync.completed"));
        var eventId = Guid.NewGuid();
        var e1 = Assert.Single(await h.S.PublishEventAsync("sync.completed", eventId));
        var e2 = Assert.Single(await h.S.PublishEventAsync("sync.completed", eventId));
        Assert.Equal(e1, e2);
        await h.WaitId(e1, e => e.IsTerminal);
        Assert.Single(await h.S.GetHistoryAsync(job.Id));
    }

    [Fact]
    public async Task SuccessDependencyCreatesChildAndRejectsCycle()
    {
        await using var h = await Harness.StartAsync();
        var parent = await h.S.RegisterAsync(Job("parent"));
        var child = await h.S.RegisterAsync(Job("child"), TriggerDefinition.AfterSuccess("parent"));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.AddTriggerAsync(parent.Id, TriggerDefinition.AfterSuccess("child")));
        var id = await h.S.TriggerNowAsync(parent.Id);
        var parentExecution = await h.WaitId(id, e => e.Status == ExecutionStatus.Succeeded);
        var childExecution = await h.WaitExecution(child.Id, e => e.Status == ExecutionStatus.Succeeded);
        Assert.Contains(parentExecution.Id.ToString("N"), childExecution.FireKey);
        Assert.Single(await h.S.GetHistoryAsync(child.Id));
    }

    [Fact]
    public void MinHeapPreservesTimeAndTieOrder()
    {
        var queue = new MinHeapTimerQueue();
        var late = new ScheduledTimer(Guid.NewGuid(), 1, false, Start.AddHours(1));
        var early = new ScheduledTimer(Guid.NewGuid(), 1, false, Start);
        var tie = new ScheduledTimer(Guid.NewGuid(), 1, true, Start);
        queue.Enqueue(late); queue.Enqueue(early); queue.Enqueue(tie);
        Assert.True(queue.TryDequeue(out var first)); Assert.Equal(early, first);
        Assert.True(queue.TryDequeue(out var second)); Assert.Equal(tie, second);
        Assert.True(queue.TryDequeue(out var third)); Assert.Equal(late, third);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public async Task FixedDelayStartsAfterActualCompletion()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = await Harness.StartAsync(probe: new Probe((_, ct) => gate.Task.WaitAsync(ct)));
        var job = await h.S.RegisterAsync(Job("delay"), TriggerDefinition.Delay(10));
        h.Clock.Advance(TimeSpan.FromSeconds(10));
        await Eventually(() => Task.FromResult(h.Probe.Calls.Count == 1));
        Assert.Null(Assert.Single(await h.S.ListTriggersAsync(job.Id)).NextAtUtc);
        h.Clock.Advance(TimeSpan.FromSeconds(7));
        gate.TrySetResult();
        var e = await h.WaitExecution(job.Id, x => x.IsTerminal);
        Assert.Equal(e.CompletedAtUtc!.Value.AddSeconds(10), Assert.Single(await h.S.ListTriggersAsync(job.Id)).NextAtUtc);
    }

    [Fact]
    public async Task QueuePolicyNeverOverlapsSameJob()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = await Harness.StartAsync(probe: new Probe((_, ct) => gate.Task.WaitAsync(ct)));
        var job = await h.S.RegisterAsync(Job("serial"));
        var a = await h.S.TriggerNowAsync(job.Id);
        var b = await h.S.TriggerNowAsync(job.Id);
        await Eventually(() => Task.FromResult(h.Probe.Calls.Count == 1));
        Assert.Equal(ExecutionStatus.Pending, (await h.S.GetExecutionAsync(b))!.Status);
        gate.TrySetResult();
        await h.WaitId(a, e => e.IsTerminal);
        await h.WaitId(b, e => e.IsTerminal);
        Assert.Equal(1, h.Probe.MaxRunning);
    }

    [Fact]
    public async Task SkipIfRunningPersistsSkippedExecution()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = await Harness.StartAsync(probe: new Probe((_, ct) => gate.Task.WaitAsync(ct)));
        var job = await h.S.RegisterAsync(Job("skip", ConcurrencyPolicy.SkipIfRunning));
        var first = await h.S.TriggerNowAsync(job.Id);
        var second = await h.S.TriggerNowAsync(job.Id);
        Assert.Equal(ExecutionStatus.Skipped, (await h.S.GetExecutionAsync(second))!.Status);
        gate.TrySetResult();
        await h.WaitId(first, e => e.IsTerminal);
    }

    [Fact]
    public async Task RetryUsesSameExecutionIdAndTimer()
    {
        await using var h = await Harness.StartAsync(probe: new Probe((ctx, _) => ctx.Attempt == 1 ? Task.FromException(new InvalidOperationException("first")) : Task.CompletedTask));
        var job = await h.S.RegisterAsync(Job("retry", retry: new(3, 5, 60, 0)));
        var id = await h.S.TriggerNowAsync(job.Id);
        var failed = await h.WaitId(id, e => e.Status == ExecutionStatus.RetryWaiting);
        Assert.Equal(Start.AddSeconds(5), failed.NextRetryAtUtc);
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        var success = await h.WaitId(id, e => e.Status == ExecutionStatus.Succeeded);
        Assert.Equal(2, success.Attempt);
        Assert.Equal(2, success.Attempts.Length);
        Assert.All(h.Probe.Calls, c => Assert.Equal(id, c.ExecutionId));
    }

    [Fact]
    public async Task TimeoutAndCancellationAreCooperative()
    {
        await using var h = await Harness.StartAsync(probe: new Probe((_, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct)));
        var job = await h.S.RegisterAsync(Job("timeout", retry: new(1), timeout: 2));
        var id = await h.S.TriggerNowAsync(job.Id);
        await Eventually(() => Task.FromResult(h.Probe.Calls.Count == 1));
        h.Clock.Advance(TimeSpan.FromSeconds(2));
        var failed = await h.WaitId(id, e => e.IsTerminal);
        Assert.Equal(AttemptOutcome.TimedOut, Assert.Single(failed.Attempts).Outcome);
        var id2 = await h.S.TriggerNowAsync(job.Id);
        await Eventually(() => Task.FromResult(h.Probe.Calls.Count == 2));
        await h.S.CancelExecutionAsync(id2);
        Assert.Equal(ExecutionStatus.Cancelled, (await h.WaitId(id2, e => e.IsTerminal)).Status);
    }

    [Fact]
    public async Task ReplaceRequestsCancellationAndWaitsForExit()
    {
        await using var h = await Harness.StartAsync(probe: new Probe((ctx, ct) => ctx.PayloadJson == "1" ? Task.Delay(Timeout.InfiniteTimeSpan, ct) : Task.CompletedTask));
        var job = await h.S.RegisterAsync(Job("replace", ConcurrencyPolicy.ReplaceRunning) with { PayloadJson = "1" });
        var first = await h.S.TriggerNowAsync(job.Id);
        await Eventually(() => Task.FromResult(h.Probe.Calls.Count == 1));
        await h.S.UpdateJobAsync(job.Id, job.Definition with { PayloadJson = "2" });
        var second = await h.S.TriggerNowAsync(job.Id);
        Assert.Equal(ExecutionStatus.Cancelled, (await h.WaitId(first, e => e.IsTerminal)).Status);
        Assert.Equal(ExecutionStatus.Succeeded, (await h.WaitId(second, e => e.IsTerminal)).Status);
        Assert.Equal(1, h.Probe.MaxRunning);
    }

    [Fact]
    public async Task RestartRecoversInterruptedRunningExecution()
    {
        var store = new MemorySchedulerStore();
        await store.OpenAsync(default);
        var job = new JobRecord(Guid.NewGuid(), 1, Job("recover", retry: new(2, 1, 5, 0)), JobStatus.Active, Start, Start);
        var id = Guid.NewGuid();
        var running = new ExecutionRecord(id, job.Id, null, 1, "test-recovery", job.Definition, Start, Start, ExecutionStatus.Running,
            Attempt: 1, StartedAtUtc: Start, Attempts: []);
        await store.CommitAsync(new(Jobs: [job], Executions: [running]), default);
        await store.DisposeAsync();
        await using var h = await Harness.StartAsync(store: store);
        var result = await h.WaitId(id, e => e.IsTerminal);
        Assert.Equal(ExecutionStatus.Succeeded, result.Status);
        Assert.Equal(2, result.Attempt);
        Assert.Equal(AttemptOutcome.Interrupted, result.Attempts[0].Outcome);
    }

    [Fact]
    public async Task StoreRejectsPartialCommitAndDuplicateFireKey()
    {
        await using var store = new MemorySchedulerStore();
        await store.OpenAsync(default);
        var job = new JobRecord(Guid.NewGuid(), 1, Job("atomic"), JobStatus.Active, Start, Start);
        var e = new ExecutionRecord(Guid.NewGuid(), job.Id, null, 1, "same", job.Definition, Start, Start, ExecutionStatus.Pending, Attempts: []);
        await store.CommitAsync(new(Jobs: [job], Executions: [e]), default);
        var other = e with { Id = Guid.NewGuid() };
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.CommitAsync(new(Jobs: [job with { Version = 2, Status = JobStatus.Paused }], Executions: [other]), default));
        Assert.Null(await store.FindExecutionAsync(other.Id, default));
        await store.CommitAsync(new(Jobs: [job with { Version = 2, Status = JobStatus.Paused }]), default);
    }

    /// <summary>确认临时参数、重放、分页与清理在同一执行生命周期中保留计划时间和幂等性。</summary>
    /// <returns>模拟时钟驱动的异步调度任务。</returns>
    [Fact]
    public async Task BackfillPagingReplayAndPruning()
    {
        var probe = new Probe((context, _) =>
        {
            context.Journal.Log("业务处理");
            context.Journal.SetResult("完成");
            return Task.CompletedTask;
        });
        await using var h = await Harness.StartAsync(probe: probe);
        var engine = Assert.IsType<SchedulerEngine>(h.S);
        var job = await h.S.RegisterAsync(Job("ops.test"));
        var first = new DateOnly(2025, 12, 28);
        var plan = new RunPlan(Guid.NewGuid(), "42", FromDate: first, ToDate: first.AddDays(2));
        var ids = await engine.RunPlanAsync(job.Id, plan);
        Assert.Equal(3, ids.Length);
        foreach (var id in ids) await h.WaitId(id, e => e.IsTerminal);
        Assert.Equal(ids, await engine.RunPlanAsync(job.Id, plan));
        var page = await engine.QueryHistoryAsync(new(job.Id, ExecutionStatus.Succeeded, Start, Start.AddMinutes(1), "OPS.TEST", 2, 2));
        Assert.Equal(3, page.Total);
        var original = Assert.Single(page.Items);
        var report = Assert.Single(original.Attempts).Report!;
        Assert.Equal(100, report.Progress);
        Assert.Contains(report.Logs, x => x.Message == "业务处理");
        Assert.Equal("完成", report.Result);
        Assert.Equal("42", original.Snapshot.PayloadJson);
        Assert.Null(Assert.Single(await h.S.ListJobsAsync()).Definition.PayloadJson);
        var replay = Assert.Single(await engine.RunPlanAsync(job.Id, new(Guid.NewGuid(), ReplayId: original.Id)));
        Assert.Equal(original.ScheduledAtUtc, (await h.WaitId(replay, e => e.IsTerminal)).ScheduledAtUtc);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RunPlanAsync(job.Id, plan with { ToDate = first.AddDays(31) }));
        h.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(4, await engine.PruneHistoryAsync(1, true));
        Assert.Equal(4, await engine.PruneHistoryAsync(1, false));
        Assert.Empty((await engine.QueryHistoryAsync(new(job.Id))).Items);
        Assert.Equal(ids, await engine.RunPlanAsync(job.Id, plan));
        Assert.Equal(4, probe.Calls.Count);
    }

    /// <summary>复制任务的全部规则都应暂停，批量状态变更遇到无效任务时不能留下部分结果。</summary>
    /// <returns>验证任务与触发器事务的一组异步操作。</returns>
    [Fact]
    public async Task CopiesPausedRulesAndBatchesAtomically()
    {
        await using var h = await Harness.StartAsync();
        var engine = Assert.IsType<SchedulerEngine>(h.S);
        var source = await engine.RegisterAsync(Job("original"), TriggerDefinition.OnEvent("received"));
        await engine.AddTriggerAsync(source.Id, TriggerDefinition.Daily("0 1 * * *"));
        var copy = await engine.RegisterWithRulesAsync(Job("copy"), null, source.Id, default);
        var rules = await engine.ListTriggersAsync(copy.Id);
        Assert.Equal(2, rules.Count);
        Assert.All(rules, t => Assert.Equal(TriggerStatus.Paused, t.Status));
        await Assert.ThrowsAsync<SchedulerValidationException>(() =>
            engine.SetJobStatusesAsync([copy.Id, Guid.NewGuid()], JobStatus.Paused));
        Assert.All(await engine.ListJobsAsync(), j => Assert.Equal(JobStatus.Active, j.Status));
        Assert.Equal(2, await engine.SetJobStatusesAsync([source.Id, copy.Id], JobStatus.Paused));
        Assert.All(await engine.ListJobsAsync(), j => Assert.Equal(JobStatus.Paused, j.Status));
    }

    /// <summary>持续故障按阈值和冷却时间合并，恢复只发一次，并验证每日清理服务。</summary>
    /// <returns>进程内告警与清理服务的异步测试结果。</returns>
    [Fact]
    public async Task AlertThresholdRecoveryAndDailyRetention()
    {
        var calls = 0;
        var probe = new Probe((_, _) => ++calls <= 3 ? Task.FromException(new Exception("失败")) : Task.CompletedTask);
        await using var h = await Harness.StartAsync(probe: probe, configure: o =>
        {
            o.AlertAfterFailures = 2;
            o.HistoryRetentionDays = 1;
        });
        var job = await h.S.RegisterAsync(Job("notice", retry: new(1)));
        for (int n = 0; n < 5; n++)
        {
            var id = await h.S.TriggerNowAsync(job.Id);
            await h.WaitId(id, e => e.IsTerminal);
        }
        Assert.Equal(new[] { "已恢复", "执行失败" }, h.Alerts.Recent.Select(a => a.Reason).ToArray());
        Assert.Equal(2, h.Alerts.Recent[1].Failures);
        Assert.Equal(2, h.Alerts.Recent[0].Occurrences);
        Assert.NotNull(h.Alerts.Recent[0].FirstUtc);
        await h.S.RegisterAsync(Job("muted", retry: new(1)) with { Alerts = new(QuietStart: new TimeOnly(0, 0), QuietEnd: new TimeOnly(23, 59)) });
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.RegisterAsync(Job("invalid") with { Alerts = new(Channel: "missing") }));
        h.Clock.Advance(TimeSpan.FromDays(2));
        await Eventually(async () => (await h.S.GetHistoryAsync(job.Id)).Count == 0);
    }

    /// <summary>直接返回对象的处理器验证默认接口实现经由原调度管道保存结果。</summary>
    public sealed class ResultJob : IScheduledJob<object>
    {
        /// <summary>返回包含大整数的业务结果，用于验证序列化和重启后读取的精度。</summary>
        /// <param name="context">本次执行上下文。</param><param name="cancellationToken">任务取消令牌。</param>
        /// <returns>用于断言的统计结果。</returns>
        public ValueTask<object> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult<object>(new { count = 7, orderId = 9007199254740993L, text = "已同步" });
    }

    /// <summary>验证对象返回和旧式无返回值的处理器可以在同一调度器里运行。</summary>
    /// <returns>真实调度队列的异步测试任务。</returns>
    [Fact]
    public async Task SavesTypedResultAndDoesNotInventMissingOutput()
    {
        await using var h = await Harness.StartAsync();
        var job = await h.S.RegisterAsync(new("typed", "result"));
        var result = await h.WaitId(await h.S.TriggerNowAsync(job.Id), e => e.IsTerminal);
        var report = Assert.Single(result.Attempts).Report!;
        Assert.Equal("json", report.ResultFormat);
        Assert.Contains("9007199254740993", report.Result);
        Assert.Contains("已同步", report.Result);
        var legacy = await h.S.RegisterAsync(Job("empty"));
        var empty = await h.WaitId(await h.S.TriggerNowAsync(legacy.Id), e => e.IsTerminal);
        Assert.Null(Assert.Single(empty.Attempts).Report!.Result);
    }

    [Fact, Trait("Category", "MySql")]
    public async Task MySqlOwnerHandoverAndFence()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL")!;
        await using var primary = new MySqlSchedulerStore(connection, new() { NodeName = "primary", HeartbeatSeconds = 1 });
        await primary.OpenAsync(default);
        var monitor = new MySqlSchedulerMonitor(connection, TimeSpan.FromMinutes(1), [],
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MySqlSchedulerMonitor>.Instance);
        Assert.Equal("正常", (await monitor.ProbeAsync(default)).Status);
        var original = primary.Owner!;
        Assert.NotNull(original.HeartbeatUtc);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var standby = new MySqlSchedulerStore(connection, new() { NodeName = "backup", WaitForOwner = true, HeartbeatSeconds = 1 });
        var wait = standby.OpenAsync(deadline.Token);
        await Eventually(async () => (await primary.ReadNodesAsync(deadline.Token)).Any(n =>
            n.Name == "backup" && n.Role == "Standby" && n.State == "Waiting"));
        Assert.Contains(await primary.ReadNodesAsync(deadline.Token), n => n.Role == "Primary" && n.State == "Healthy");
        Assert.False(wait.IsCompleted);
        await primary.DisposeAsync();
        await wait;
        Assert.True(standby.Owner!.Epoch > original.Epoch);
        Assert.DoesNotContain(await standby.ReadNodesAsync(default), n => n.Name == "backup" && n.Role == "Standby");
        await standby.HeartbeatAsync(default);
        // 原主重新加入不能挤掉当前持有者。仅在隔离库模拟世代变化，验证迟到提交被拒绝。
        await Assert.ThrowsAsync<InvalidOperationException>(() => primary.OpenAsync(default));
        await using var db = new MySqlConnector.MySqlConnection(connection);
        await db.OpenAsync();
        using var cmd = new MySqlConnector.MySqlCommand("UPDATE es_owner SET epoch=epoch+1 WHERE slot=1", db);
        await cmd.ExecuteNonQueryAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => standby.CommitAsync(new(), default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => standby.HeartbeatAsync(default));
        await standby.DisposeAsync();
        Assert.Equal("调度器离线", (await monitor.ProbeAsync(default)).Status);
    }

    [Fact, Trait("Category", "MySql")]
    public async Task MySqlRoundTripAndExclusiveOwner()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL") ?? throw new InvalidOperationException("Set ES_TEST_MYSQL and initialize sql/001_init.sql.");
        Guid id;
        var key = "mysql-" + Guid.NewGuid().ToString("N");
        await using (var h = await Harness.StartAsync(store: new MySqlSchedulerStore(connection)))
        {
            var job = await h.S.RegisterAsync(new(key, "result"));
            id = await h.S.TriggerNowAsync(job.Id);
            await h.WaitId(id, e => e.Status == ExecutionStatus.Succeeded);
            await using var competing = new MySqlSchedulerStore(connection);
            await Assert.ThrowsAsync<InvalidOperationException>(() => competing.OpenAsync(default));
        }
        await using var restarted = await Harness.StartAsync(store: new MySqlSchedulerStore(connection));
        var restored = await restarted.S.GetExecutionAsync(id);
        Assert.Equal(ExecutionStatus.Succeeded, restored!.Status);
        var engine = (SchedulerEngine)restarted.S;
        var row = Assert.Single(await engine.StatisticsAsync(null, null), x => x.JobId == restored.JobId);
        Assert.Equal(1, row.Succeeded);
        Assert.Equal(id, row.LastId);
        Assert.Equal(id, Assert.Single(await engine.ExportHistoryAsync(new(JobId: restored.JobId))).ExecutionId);
        var original = Assert.Single(await engine.RevisionsAsync(restored.JobId, default));
        await engine.UpdateJobAsync(restored.JobId, original.Definition with { Owner = "测试", Tags = ["归档"] });
        Assert.Equal(3, await engine.RestoreAsync(restored.JobId, original.Id, 2, default));
        Assert.Equal("回滚自 v1", (await engine.RevisionsAsync(restored.JobId, default))[0].Action);
        Assert.Equal(1, (await engine.QueryHistoryAsync(new(JobId: restored.JobId, MinDurationMs: 0, MaxDurationMs: 0))).Total);
        Assert.Equal(0, (await engine.QueryHistoryAsync(new(JobId: restored.JobId, View: "failures"))).Total);
        Assert.Contains("9007199254740993", Assert.Single(restored.Attempts).Report!.Result);
        Assert.Contains(await restarted.S.ListJobsAsync(), j => j.Definition.Key == key);
        var template = await engine.SaveWorkflowAsync(new("test", [new("node", restored.JobId, [])]));
        var run = await engine.ControlWorkflowAsync(template.Id, "start", Guid.NewGuid());
        await Eventually(async () => (await engine.WorkflowsAsync()).Any(f => f.Id == run.Id && f.Status == "Succeeded"));
        restarted.Clock.Advance(TimeSpan.FromDays(3));
        Assert.True(await engine.PruneHistoryAsync(1, true, category: HistoryCategory.Logs) > 0);
        Assert.True(await engine.PruneHistoryAsync(1, false, category: HistoryCategory.Logs) > 0);
        var trimmed = await engine.GetExecutionAsync(id);
        Assert.Empty(trimmed!.Attempts[0].Report!.Logs);
        Assert.NotNull(trimmed.Attempts[0].Report!.Result);
        Assert.True(await engine.PruneHistoryAsync(1, false, category: HistoryCategory.Success, archive: true) > 0);
        Assert.Null(await engine.GetExecutionAsync(id));
        var check = new MySqlSchedulerStore(connection);
        Assert.NotNull(await check.ArchivedAsync(id, default));
        var sample = await engine.SampleSpaceAsync(default);
        Assert.Contains(sample, s => s.Name == "execution_logs_sample");
        Assert.NotEmpty(await check.ReadManagementAsync(new(Action: "空间基线"), default));
        Assert.NotNull(row.LastSuccessAtUtc);
        await engine.AuditAsync("告警", restored.JobId, true, "验证筛选");
        var notice = Assert.Single(await check.ReadManagementAsync(new(Target: restored.JobId, Action: "告警", ReasonContains: "验证", Acknowledged: false), default));
        await engine.AuditAsync("告警确认", notice.Id, true);
        Assert.True(Assert.Single(await check.ReadManagementAsync(new(EntryId: notice.Id, Acknowledged: true), default)).Acknowledged);
    }

    [Fact]
    public async Task BatchStatisticsAndHistoryFilters()
    {
        await using var h = await Harness.StartAsync(probe: new Probe((_, _) => throw new InvalidOperationException("failed")));
        var engine = (SchedulerEngine)h.S;
        var job = await h.S.RegisterAsync(new("batch", "test", Retry: new(1)));
        var paused = await h.S.RegisterAsync(new("paused", "test"));
        await h.S.SetJobStatusAsync(paused.Id, JobStatus.Paused);
        var batch = new BatchRun(Guid.NewGuid(), [job.Id, paused.Id, job.Id]);
        var results = await engine.RunBatchAsync(batch);
        Assert.Equal(2, results.Length);
        Assert.NotNull(results[1].Error);
        var original = results[0].ExecutionId!.Value;
        await h.WaitId(original, row => row.IsTerminal);
        Assert.Equal(original, (await engine.RunBatchAsync(batch))[0].ExecutionId);
        var stats = Assert.Single(await engine.StatisticsAsync(null, null));
        Assert.Equal(1, stats.Failed);
        Assert.Equal(original, stats.LastId);
        Assert.Equal(0, (await engine.QueryHistoryAsync(new(MinDurationMs: 1))).Total);
        Assert.Equal(1, (await engine.QueryHistoryAsync(new(View: "failures", MaxDurationMs: 0))).Total);
        Assert.Throws<SchedulerValidationException>(() => new ExecutionQuery(MinDurationMs: 2, MaxDurationMs: 1).Normalize());
        var retry = new BatchRun(Guid.NewGuid(), [original], true);
        var id = (await engine.RunBatchAsync(retry))[0].ExecutionId!.Value;
        Assert.NotEqual(original, id);
        Assert.Equal(id, (await engine.RunBatchAsync(retry))[0].ExecutionId);
    }

    [Fact]
    public async Task BackfillRespectsRuleAndSerialRetries()
    {
        var probe = new Probe((ctx, _) => ctx.Attempt == 1 ? Task.FromException(new Exception("retry")) : Task.CompletedTask);
        await using var h = await Harness.StartAsync(probe: probe);
        var engine = (SchedulerEngine)h.S;
        var job = await h.S.RegisterAsync(new("ordered", "test", Concurrency: ConcurrencyPolicy.AllowConcurrent, Retry: new(2, 1, 1, 0)));
        var rule = await h.S.AddTriggerAsync(job.Id, TriggerDefinition.Daily("* * * * *", "UTC"));
        var range = new SlotRange(rule.Id, Start.AddMinutes(-1), Start, rule.Generation);
        Assert.Equal(2, (await engine.PreviewBackfillAsync(job.Id, range)).Length);
        var plan = new RunPlan(Guid.NewGuid(), Range: range, BatchLimit: 1);
        var ids = await engine.RunPlanAsync(job.Id, plan);
        await h.WaitId(ids[0], r => r.Status == ExecutionStatus.RetryWaiting);
        Assert.Single(probe.Calls);
        Assert.Equal(ids, await engine.RunPlanAsync(job.Id, plan));
        h.Clock.Advance(TimeSpan.FromSeconds(2));
        await h.WaitId(ids[1], r => r.Status == ExecutionStatus.RetryWaiting);
        Assert.Equal(3, probe.Calls.Count);
        Assert.Equal(ExecutionStatus.Succeeded, (await h.S.GetExecutionAsync(ids[0]))!.Status);
    }

    [Fact]
    public async Task OverflowAutoPauseAndReview()
    {
        await using var h = await Harness.StartAsync(probe: new Probe((_, _) => Task.FromException(new Exception("dead"))),
            configure: o => { o.PendingLimit = 1; o.PauseAfterFailures = 1; });
        var engine = (SchedulerEngine)h.S;
        var job = await h.S.RegisterAsync(new("review", "test", Retry: new(2, 1, 1, 0)));
        var id = await h.S.TriggerNowAsync(job.Id);
        await h.WaitId(id, r => r.Status == ExecutionStatus.RetryWaiting);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.RunPlanAsync(job.Id, new(Guid.NewGuid())));
        h.Clock.Advance(TimeSpan.FromSeconds(2));
        var row = await h.WaitId(id, r => r.Status == ExecutionStatus.DeadLetter);
        Assert.Equal(JobStatus.Paused, Assert.Single(await h.S.ListJobsAsync()).Status);
        await engine.ReviewAsync(id, "review", "正在修复", row.Version);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ReviewAsync(id, "resolved", "旧表单", row.Version));
        await h.S.SetJobStatusAsync(job.Id, JobStatus.Active);
        var retry = Assert.Single(await engine.RunPlanAsync(job.Id, new(Guid.NewGuid(), ReplayId: id)));
        Assert.Equal(retry, (await h.S.GetExecutionAsync(id))!.Review!.ReplayId);
    }

    [Fact]
    public async Task CalendarHolidaysQuotaAndScheduledResume()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var day = DateOnly.FromDateTime(Start.UtcDateTime);
        var d = TriggerDefinition.Daily("0 1 * * *", "UTC") with { Calendar = new(true, [day], [day.AddDays(1)], [day.AddDays(2)]), MaxFires = 1 };
        var preview = CronPreview.GetNextFive(d.Cron!, d.TimeZoneId, day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), null, d);
        Assert.Equal(day.AddDays(1), DateOnly.FromDateTime(Assert.Single(preview).UtcDateTime));
        var job = await h.S.RegisterAsync(new("window", "test"), TriggerDefinition.Rate(5) with { MaxFires = 1 });
        var t = Assert.Single(await h.S.ListTriggersAsync(job.Id));
        await engine.SuspendUntilAsync(t.Id, Start.AddSeconds(6));
        h.Clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(await h.S.GetHistoryAsync(job.Id));
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.WaitExecution(job.Id, x => x.IsTerminal);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var after = Assert.Single(await h.S.ListTriggersAsync(job.Id));
        Assert.Equal(1, after.Fired);
        Assert.Null(after.NextAtUtc);
        Assert.Single(await h.S.GetHistoryAsync(job.Id));
    }

    [Fact]
    public async Task WorkflowJoinsOnceAndKeepsRunsIsolated()
    {
        await using var h = await Harness.StartAsync();
        var s = (SchedulerEngine)h.S;
        var a = await h.S.RegisterAsync(new("wf-a", "test"));
        var b = await h.S.RegisterAsync(new("wf-b", "test"));
        var c = await h.S.RegisterAsync(new("wf-c", "test"));
        var template = await s.SaveWorkflowAsync(new("daily", [
            new("a",a.Id,[]),new("b",b.Id,[]),new("join",c.Id,["a","b"])]));
        var first = Guid.NewGuid();
        await s.ControlWorkflowAsync(template.Id, "start", first);
        await s.ControlWorkflowAsync(template.Id, "start", first);
        await s.ControlWorkflowAsync(template.Id, "start", Guid.NewGuid());
        await Eventually(async () => (await s.WorkflowsAsync()).Count(f => f.Status == "Succeeded") == 2);
        Assert.Equal(2, h.Probe.Calls.Count(ctx => ctx.JobId == c.Id));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => s.SaveWorkflowAsync(new("cycle", [
            new("a",a.Id,["b"]),new("b",b.Id,["a"])])));
    }

    /// <summary>只有一个队列名额时，父任务完成释放的名额应可供下游复用。</summary>
    /// <returns>验证字段判断、默认路径及参数传递的异步任务。</returns>
    [Fact]
    public async Task WorkflowFieldMappingAndDefaultBranch()
    {
        await using var h = await Harness.StartAsync(configure: o => o.PendingLimit = 1);
        var engine = (SchedulerEngine)h.S;
        var result = await h.S.RegisterAsync(new("wf-source", "result"));
        var child = await h.S.RegisterAsync(new("wf-target", "test"));
        var template = await engine.SaveWorkflowAsync(new("routing", [
            new("source",result.Id,[]),
            new("match",child.Id,["source"],Source:"source",Field:"count",Expected:"7",Parameter:"amount"),
            new("miss",child.Id,["source"],Source:"source",Field:"count",Expected:"8"),
            new("fallback",child.Id,["miss"],When:"default")], 1));
        var run = await engine.ControlWorkflowAsync(template.Id, "start", Guid.NewGuid());
        await Eventually(async () => (await engine.WorkflowsAsync()).Single(f => f.Id == run.Id).Status == "Succeeded");
        Assert.Equal(2, h.Probe.Calls.Count);
        Assert.Equal("{\"amount\":7}", h.Probe.Calls.First().PayloadJson);
        var steps = (await engine.WorkflowsAsync()).Single(f => f.Id == run.Id).Steps;
        Assert.Equal("Skipped", steps["miss"].State);
        Assert.Equal("Succeeded", steps["fallback"].State);
        Assert.Null(steps["source"].Output);
    }

    /// <summary>自定义脱敏规则在尝试内生效，保留原始处理参数且不泄露到日志、正文及错误中。</summary>
    /// <returns>执行和检查任务。</returns>
    [Fact]
    public async Task CustomMaskCoversLogsResultsAndErrors()
    {
        await using var host = await Harness.StartAsync(probe: new Probe((ctx, _) =>
        {
            ctx.Journal.Log("customer-code=private-value");
            ctx.Journal.SetJsonResult(new { customerCode = "private-value", count = 3 });
            throw new Exception("customer_code=private-value");
        }), configure: o => o.SensitiveFields = ["CustomerCode"]);
        var job = await host.S.RegisterAsync(Job("mask", retry: new(1)));
        var id = await host.S.TriggerNowAsync(job.Id);
        var result = await host.WaitId(id, e => e.IsTerminal);
        var text = System.Text.Json.JsonSerializer.Serialize(result.Attempts);
        Assert.DoesNotContain("private-value", text);
        Assert.Contains("***", text);
        Assert.Contains("count", text);
    }

    /// <summary>模拟进程重启，验证暂停的渠道保持静默，并从保留的执行恢复最近成功时间。</summary>
    /// <returns>不实际连接外部通知服务。</returns>
    [Fact]
    public async Task ChannelSwitchAndWatchSurviveRestart()
    {
        var store = new MemorySchedulerStore();
        void Configure(SchedulerOptions options)
        {
            options.Channels = [new() { Name = "local", Address = "http://127.0.0.1:1/" }];
            options.AlertNoSuccessMinutes = 1;
        }
        await using (var first = await Harness.StartAsync(store, configure: Configure))
        {
            var engine = (SchedulerEngine)first.S;
            Assert.False(await engine.SetChannelAsync("local", false, default));
            var j = await first.S.RegisterAsync(Job("watched"));
            var id = await first.S.TriggerNowAsync(j.Id);
            await first.WaitId(id, e => e.Status == ExecutionStatus.Succeeded);
            await first.S.RegisterAsync(Job("never"));
        }
        await using var second = await Harness.StartAsync(store, configure: Configure);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => second.Alerts.TestChannelAsync("local", default));
        second.Clock.Advance(TimeSpan.FromMinutes(2));
        await Eventually(async () => { await second.S.GetSnapshotAsync(); return second.Alerts.Recent.Length == 2; });
        Assert.Contains(second.Alerts.Recent, e => e.JobKey == "watched" && e.Reason == "长时间未成功");
        Assert.Contains(second.Alerts.Recent, e => e.JobKey == "never" && e.Reason == "观察期内无成功记录");
        Assert.True(await ((SchedulerEngine)second.S).SetChannelAsync("local", true, default));
    }

    /// <summary>暂停时让正在运行的入口结束，恢复后允许已排队的并行节点及任一成功分支各执行一次。</summary>
    /// <returns>通过单 Worker 构造确定的派发顺序。</returns>
    [Fact]
    public async Task WorkflowPauseBlocksPendingAndAnyFiresOnce()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe((context, ct) => context.JobKey == "first" ? gate.Task.WaitAsync(ct) : Task.CompletedTask);
        await using var host = await Harness.StartAsync(probe: probe, configure: o => o.MaxWorkers = 1);
        var engine = (SchedulerEngine)host.S;
        var first = await engine.RegisterAsync(Job("first"));
        var second = await engine.RegisterAsync(Job("second"));
        var either = await engine.RegisterAsync(Job("either"));
        var definition = await engine.SaveWorkflowAsync(new("parallel", [
            new("a", first.Id, []), new("b", second.Id, []), new("either", either.Id, ["a", "b"], "any")]));
        var run = await engine.ControlWorkflowAsync(definition.Id, "start", Guid.NewGuid());
        await Eventually(() => Task.FromResult(probe.Calls.Count == 1));
        await engine.ControlWorkflowAsync(run.Id, "pause", default);
        gate.SetResult();
        await host.WaitId(run.Steps["a"].ExecutionId!.Value, e => e.IsTerminal);
        Assert.Equal(ExecutionStatus.Pending, (await engine.GetExecutionAsync(run.Steps["b"].ExecutionId!.Value))!.Status);
        Assert.Single(probe.Calls);
        await engine.ControlWorkflowAsync(run.Id, "resume", default);
        await Eventually(async () => (await engine.WorkflowsAsync()).Single(f => f.Id == run.Id).Status == "Succeeded");
        Assert.Single(probe.Calls, c => c.JobId == either.Id);
        Assert.Equal(3, probe.Calls.Count);
    }

    /// <summary>自动重试未耗尽前不可执行失败分支，整批重试应保留原始实例及失败现场。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task WorkflowFailureBranchWaitsForTerminalOutcome()
    {
        var calls = 0;
        var probe = new Probe((ctx, _) => ctx.JobKey == "origin" && Interlocked.Increment(ref calls) <= 2
            ? Task.FromException(new Exception("retry")) : Task.CompletedTask);
        await using var host = await Harness.StartAsync(probe: probe);
        var engine = (SchedulerEngine)host.S;
        var first = await engine.RegisterAsync(Job("origin", retry: new(2, 1, 1, 0)));
        var failure = await engine.RegisterAsync(Job("failure"));
        var definition = await engine.SaveWorkflowAsync(new("repair", [
            new("a", first.Id, []), new("repair", failure.Id, ["a"], "failure")]));
        var run = await engine.ControlWorkflowAsync(definition.Id, "start", Guid.NewGuid());
        await host.WaitId(run.Steps["a"].ExecutionId!.Value, e => e.Status == ExecutionStatus.RetryWaiting);
        Assert.Single(probe.Calls);
        host.Clock.Advance(TimeSpan.FromSeconds(2));
        await Eventually(async () => (await engine.WorkflowsAsync()).Single(f => f.Id == run.Id).Status == "Failed");
        var retry = await engine.ControlWorkflowAsync(run.Id, "retry", Guid.NewGuid());
        Assert.Equal(run.Id, retry.RetryOf);
        await Eventually(async () => (await engine.WorkflowsAsync()).Single(f => f.Id == retry.Id).Status == "Succeeded");
        Assert.Single(probe.Calls, c => c.JobId == failure.Id);
        Assert.Equal("Failed", (await engine.WorkflowsAsync()).Single(f => f.Id == run.Id).Status);
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await condition()) await Task.Delay(10, timeout.Token);
    }
    /// <summary>同任务并发时仍有一个实例在执行，任务管理指示器必须保持，最后一个实例完成才移除。</summary>
    /// <returns>依次释放两个并发实例并检查快照。</returns>
    [Fact]
    public async Task RunningIndicatorWaitsForLastParallelInstance()
    {
        var gates = new ConcurrentDictionary<Guid, TaskCompletionSource>();
        var probe = new Probe((ctx, ct) => gates.GetOrAdd(ctx.ExecutionId,
            _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(ct));
        await using var h = await Harness.StartAsync(probe: probe);
        var job = await h.S.RegisterAsync(Job("parallel-indicator", ConcurrencyPolicy.AllowConcurrent));
        var first = await h.S.TriggerNowAsync(job.Id);
        var second = await h.S.TriggerNowAsync(job.Id);
        await Eventually(() => Task.FromResult(gates.Count == 2));
        Assert.Equal(2, (await h.S.GetSnapshotAsync()).RunningByJob[job.Id]);
        gates[first].SetResult();
        await h.WaitId(first, e => e.IsTerminal);
        Assert.Equal(1, (await h.S.GetSnapshotAsync()).RunningByJob[job.Id]);
        gates[second].SetResult();
        await h.WaitId(second, e => e.IsTerminal);
        Assert.Empty((await h.S.GetSnapshotAsync()).RunningByJob);
    }

    /// <summary>在同一工作槽被占用时验证首次排队、阈值继承、未设阈值和等待倒序。</summary>
    /// <returns>模拟时钟推进后的分页测试。</returns>
    [Fact]
    public async Task FirstDispatchQueueFiltersByDeadlineAndOrdersOldestFirst()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var h = await Harness.StartAsync(probe: new Probe((_, ct) => gate.Task.WaitAsync(ct)),
            configure: options => { options.MaxWorkers = 1; options.AlertDelaySeconds = 5; });
        var engine = (SchedulerEngine)h.S;
        var job = await h.S.RegisterAsync(Job("busy"));
        var unlimited = await h.S.RegisterAsync(Job("disabled") with { Alerts = new(Enabled: false) });
        try
        {
            var first = await h.S.TriggerNowAsync(job.Id);
            await h.WaitId(first, e => e.Status == ExecutionStatus.Running);
            var snapshot = await engine.GetSnapshotAsync();
            Assert.Equal(1, snapshot.RunningByJob[job.Id]);
            Assert.False(snapshot.RunningByJob.ContainsKey(unlimited.Id));
            var older = await h.S.TriggerNowAsync(job.Id);
            h.Clock.Advance(TimeSpan.FromSeconds(5));
            var newer = await h.S.TriggerNowAsync(unlimited.Id);
            var all = await engine.QueryHistoryAsync(new(Analysis: "waiting"));
            Assert.Equal(new[] { older, newer }, all.Items.Select(e => e.Id));
            Assert.Equal(older, Assert.Single((await engine.QueryHistoryAsync(new(Analysis: "overdue"))).Items).Id);
            Assert.Equal(newer, Assert.Single((await engine.QueryHistoryAsync(new(Analysis: "unlimited"))).Items).Id);
        }
        finally { gate.TrySetResult(); }
    }

    public sealed class Probe(Func<JobExecutionContext, CancellationToken, Task>? action = null)
    {
        public ConcurrentQueue<JobExecutionContext> Calls { get; } = new();
        private int _running, _max;
        public int MaxRunning => Volatile.Read(ref _max);
        public async Task Run(JobExecutionContext ctx, CancellationToken ct)
        {
            var count = Interlocked.Increment(ref _running);
            int old;
            do { old = _max; } while (count > old && Interlocked.CompareExchange(ref _max, count, old) != old);
            Calls.Enqueue(ctx);
            try { if (action is not null) await action(ctx, ct); }
            finally { Interlocked.Decrement(ref _running); }
        }
    }
    public sealed class ProbeJob(Probe probe) : IScheduledJob
    {
        public async ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken ct) => await probe.Run(context, ct);
    }
    private sealed class Harness(IHost host, FakeTimeProvider clock, Probe probe) : IAsyncDisposable
    {
        public FakeTimeProvider Clock { get; } = clock;
        public Probe Probe { get; } = probe;
        /// <summary>测试仅读取宿主进程的告警队列，不向外部发送通知。</summary>
        public SchedulerAlerts Alerts { get; } = host.Services.GetRequiredService<SchedulerAlerts>();
        public IScheduler S { get; } = host.Services.GetRequiredService<IScheduler>();
        public static async Task<Harness> StartAsync(ISchedulerStore? store = null, Probe? probe = null, Action<SchedulerOptions>? configure = null)
        {
            var clock = new FakeTimeProvider(Start);
            probe ??= new Probe();
            var builder = Host.CreateApplicationBuilder();
            builder.Services.AddSingleton(probe);
            var sb = builder.Services.AddEventScheduler(o => { o.MaxWorkers = 4; configure?.Invoke(o); }).UseClock(clock).AddJob<ProbeJob>("test").AddJob<ResultJob>("result");
            if (store is not null) sb.UseStore(_ => store);
            var host = builder.Build();
            try
            {
                await host.StartAsync();
                var h = new Harness(host, clock, probe);
                await h.S.GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(15));
                return h;
            }
            catch { host.Dispose(); throw; }
        }
        public async Task<ExecutionRecord> WaitExecution(Guid jobId, Func<ExecutionRecord, bool> predicate)
        {
            ExecutionRecord? value = null;
            await Eventually(async () => (value = (await S.GetHistoryAsync(jobId)).FirstOrDefault(predicate)) is not null);
            return value!;
        }
        public async Task<ExecutionRecord> WaitId(Guid id, Func<ExecutionRecord, bool> predicate)
        {
            ExecutionRecord? value = null;
            await Eventually(async () => (value = await S.GetExecutionAsync(id)) is not null && predicate(value));
            return value!;
        }
        public async ValueTask DisposeAsync() { try { await host.StopAsync(); } finally { host.Dispose(); } }
    }
    private sealed class CountingStore : ISchedulerStore
    {
        private readonly MemorySchedulerStore _inner = new();
        private int _accesses;
        public int Accesses => Volatile.Read(ref _accesses);
        public Task<StoreSnapshot> OpenAsync(CancellationToken ct) { Interlocked.Increment(ref _accesses); return _inner.OpenAsync(ct); }
        public Task CommitAsync(StoreChange change, CancellationToken ct) { Interlocked.Increment(ref _accesses); return _inner.CommitAsync(change, ct); }
        public Task<ExecutionRecord?> FindExecutionAsync(Guid id, CancellationToken ct) { Interlocked.Increment(ref _accesses); return _inner.FindExecutionAsync(id, ct); }
        public Task<ExecutionRecord?> FindByFireKeyAsync(string key, CancellationToken ct) { Interlocked.Increment(ref _accesses); return _inner.FindByFireKeyAsync(key, ct); }
        public Task<IReadOnlyList<ExecutionRecord>> HistoryAsync(Guid? id, int limit, CancellationToken ct) { Interlocked.Increment(ref _accesses); return _inner.HistoryAsync(id, limit, ct); }
        public ValueTask DisposeAsync() => _inner.DisposeAsync();
    }
}
