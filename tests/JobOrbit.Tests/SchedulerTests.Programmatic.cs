using JobOrbit.Persistence.MySql;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>覆盖宿主通过 IScheduler 按类型预约业务操作、运行期创建规则和跨进程恢复的契约。</summary>
public sealed partial class SchedulerTests
{
    /// <summary>模拟订单服务投递的最小消息，处理器从执行快照读取订单标识。</summary>
    private sealed record PaymentCheck(Guid OrderId);

    /// <summary>多个订单共用处理器和任务定义，关闭手动执行不影响业务侧的预约。</summary>
    /// <returns>验证并发首次创建、重投去重、支付撤销、参数隔离和到期时间。</returns>
    [Fact]
    public async Task ProgrammaticReservationsReuseDefinitionButIsolateOrders()
    {
        await using var h = await Harness.StartAsync(configure: o => o.ManualRunsEnabled = false);
        var unpaid = Guid.NewGuid();
        var paid = Guid.NewGuid();
        var due = Start.AddMinutes(30).ToOffset(TimeSpan.FromHours(8));
        var ids = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
            h.S.ScheduleAtAsync<ProbeJob>(due, new PaymentCheck(unpaid), unpaid)));
        var first = Assert.Single(ids.Distinct());
        var second = await h.S.ScheduleAfterAsync<ProbeJob>(TimeSpan.FromMinutes(30), new PaymentCheck(paid), paid);
        Assert.NotEqual(first, second);
        var job = Assert.Single(await h.S.ListJobsAsync());
        Assert.Equal("test", job.Definition.Key);
        Assert.Null(job.Definition.PayloadJson);
        Assert.Empty(await h.S.ListTriggersAsync(job.Id));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.TriggerAfterAsync(job.Id, TimeSpan.FromSeconds(1)));
        Assert.Equal(ExecutionStatus.Cancelled, (await h.S.CancelExecutionAsync(second)).Status);
        h.Clock.Advance(TimeSpan.FromSeconds(1799));
        Assert.Equal(first, await h.S.ScheduleAfterAsync<ProbeJob>(TimeSpan.FromHours(1), requestId: unpaid));
        Assert.Empty(h.Probe.Calls);
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        var row = await h.WaitId(first, e => e.IsTerminal);
        Assert.Equal(ExecutionStatus.Succeeded, row.Status);
        Assert.Equal(due.UtcDateTime, row.StartedAtUtc!.Value.UtcDateTime);
        Assert.Equal(unpaid, Assert.Single(h.Probe.Calls).GetPayload<PaymentCheck>().OrderId);
    }

    /// <summary>迟到的预约应立刻检查，避免从消息消费时间重新等待；关闭和删除状态不会被重新创建绕过。</summary>
    /// <returns>验证绝对时间、注册冲突与暂停保护。</returns>
    [Fact]
    public async Task ProgrammaticDeadlinePreservesOriginalDueAndRespectsJobState()
    {
        await using var h = await Harness.StartAsync();
        var due = Start.AddMinutes(-2);
        var id = await h.S.ScheduleAtAsync<ProbeJob>(due, jobKey: "orders.expire");
        var done = await h.WaitId(id, e => e.IsTerminal);
        Assert.Equal(due, done.ScheduledAtUtc);
        Assert.Equal(Start, done.StartedAtUtc);
        Assert.Throws<SchedulerValidationException>(() => Assert.Single(h.Probe.Calls).GetPayload<PaymentCheck>());
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.ScheduleAtAsync<ResultJob>(due, jobKey: "orders.expire"));
        foreach (var state in new[] { JobStatus.Paused, JobStatus.Deleted })
        {
            await h.S.SetJobStatusAsync(done.JobId, state);
            await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.ScheduleAtAsync<ProbeJob>(due, jobKey: "orders.expire"));
        }
        Assert.Single(await h.S.ListJobsAsync());
        Assert.Single(h.Probe.Calls);
    }

    /// <summary>无效请求、越权和容量不足都不能留下孤立的任务定义或误报受理成功。</summary>
    /// <returns>验证首次创建的原子性及业务请求和管理请求不同的去重范围。</returns>
    [Fact]
    public async Task ProgrammaticReservationsRejectInvalidOrFullWithoutCreatingJobs()
    {
        await using var h = await Harness.StartAsync(configure: o => { o.PendingLimit = 1; o.SkipOnOverflow = true; });
        var delay = TimeSpan.FromMinutes(1);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.ScheduleAfterAsync<ProbeJob>(TimeSpan.Zero));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.ScheduleAfterAsync<ProbeJob>(delay, requestId: Guid.Empty));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.ScheduleAfterAsync<ProbeJob>(delay, new string('a', 65537)));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.ScheduleAtAsync<ProbeJob>(default));
        using (SchedulerAccess.Enter(new("reader", ["*"], ["view"])))
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => h.S.ScheduleAfterAsync<ProbeJob>(delay));
        using (SchedulerAccess.Enter(new("east", ["east"], ["*"])))
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => h.S.ScheduleAfterAsync<ProbeJob>(delay));
        Assert.Empty(await h.S.ListJobsAsync());
        var request = Guid.NewGuid();
        var id = await h.S.ScheduleAfterAsync<ProbeJob>(delay, requestId: request);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.ScheduleAfterAsync<ProbeJob>(delay, jobKey: "another"));
        var only = Assert.Single(await h.S.ListJobsAsync());
        await h.S.CancelExecutionAsync(id);
        Assert.NotEqual(id, await h.S.TriggerAfterAsync(only.Id, delay, request));
    }

    /// <summary>周期规则重复声明不得重置游标、覆盖管理端暂停状态或重复创建触发器。</summary>
    /// <returns>验证固定频率、默认参数、规则冲突、暂停与时间精度边界。</returns>
    [Fact]
    public async Task ProgrammaticScheduleIsIdempotentAndKeepsTriggerState()
    {
        await using var h = await Harness.StartAsync();
        var rule = TriggerDefinition.Rate(TimeSpan.FromSeconds(10));
        var jobs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            h.S.ScheduleAsync<ProbeJob>("inventory", rule, new { store = 1 }, name: "库存", group: "业务")));
        var job = Assert.Single(jobs.DistinctBy(j => j.Id));
        Assert.Equal("业务", job.Definition.Group);
        Assert.Equal("库存", job.Definition.Name);
        h.Clock.Advance(TimeSpan.FromSeconds(10));
        await h.WaitExecution(job.Id, row => row.IsTerminal);
        var trigger = Assert.Single(await h.S.ListTriggersAsync(job.Id));
        Assert.Equal(Start.AddSeconds(20), trigger.NextAtUtc);
        var paused = await h.S.SetTriggerStatusAsync(trigger.Id, TriggerStatus.Paused);
        Assert.Equal(job.Id, (await h.S.ScheduleAsync<ProbeJob>("inventory", rule, new { store = 1 })).Id);
        await Assert.ThrowsAsync<SchedulerValidationException>(() =>
            h.S.ScheduleAsync<ProbeJob>("inventory", TriggerDefinition.Delay(TimeSpan.FromMinutes(1))));
        Assert.Equal(paused, Assert.Single(await h.S.ListTriggersAsync(job.Id)));
        Assert.Equal(1, Assert.Single(h.Probe.Calls).GetPayload<Dictionary<string, int>>()["store"]);
        Assert.Throws<SchedulerValidationException>(() => TriggerDefinition.Rate(TimeSpan.FromMilliseconds(1500)));
        Assert.Throws<SchedulerValidationException>(() => TriggerDefinition.Delay(TimeSpan.FromDays(3651)));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => h.S.ScheduleAsync<ProbeJob>("invalid", TriggerDefinition.Daily("bad")));
        Assert.Single(await h.S.ListJobsAsync());
    }

    /// <summary>在真实 MySQL 中验证任务和首笔业务预约一次写入，重启后无需重新注册任务或持久化 CLR 类型名。</summary>
    /// <returns>验证数据库恢复、执行参数和业务幂等标识。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task MySqlProgrammaticReservationSurvivesRestart()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL") ?? throw new InvalidOperationException("Set ES_TEST_MYSQL.");
        var order = Guid.NewGuid();
        var key = "orders-" + order.ToString("N");
        Guid id;
        await using (var first = await Harness.StartAsync(new MySqlSchedulerStore(connection)))
            id = await first.S.ScheduleAtAsync<ProbeJob>(Start.AddMinutes(30), new PaymentCheck(order), order, key);
        await using var second = await Harness.StartAsync(new MySqlSchedulerStore(connection));
        Assert.Equal(id, await second.S.ScheduleAfterAsync<ProbeJob>(TimeSpan.FromHours(1), requestId: order, jobKey: key));
        second.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(ExecutionStatus.Succeeded, (await second.WaitId(id, e => e.IsTerminal)).Status);
        Assert.Equal(order, Assert.Single(second.Probe.Calls, call => call.ExecutionId == id).GetPayload<PaymentCheck>().OrderId);
    }
}
