using System.Diagnostics;
using JobOrbit.Persistence.MySql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using MySqlConnector;
using Xunit;
using Xunit.Abstractions;

namespace JobOrbit.Tests;

/// <summary>用真实调度邮箱验证过载、预约竞争、可靠订阅和业务事务，MySQL 只使用测试连接。</summary>
public sealed class DeliveryTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Start = new(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
    private static string Database => Environment.GetEnvironmentVariable("ES_TEST_MYSQL") ??
        throw new InvalidOperationException("需要隔离的 ES_TEST_MYSQL。");

    /// <summary>验证是否在派发前恢复了数据库中的业务正文。</summary>
    private sealed class Probe : IScheduledJob
    {
        /// <inheritdoc/>
        public ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken ct)
        {
            if (context.JobKey.StartsWith("outbox-") && !context.PayloadJson!.Contains("orderId"))
                throw new InvalidOperationException("缺少业务参数");
            return ValueTask.CompletedTask;
        }
    }

    private static IHost Build(FakeTimeProvider clock, Action<SchedulerOptions>? configure = null,
        ISchedulerStore? store = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var scheduler = builder.Services.AddJobOrbit(configure).UseClock(clock).AddJob<Probe>("ab.probe");
        if (store != null) scheduler.UseStore(_ => store);
        return builder.Build();
    }

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!await condition()) await Task.Delay(15, timeout.Token);
    }

    /// <summary>休眠预约不得占用关键名额，已到期的积压不能无限制进入就绪队列。</summary>
    /// <returns>验证普通任务拒绝、关键任务预留和限量激活。</returns>
    [Fact]
    public async Task ProtectsCriticalAdmissionAndLimitsWakeup()
    {
        var clock = new FakeTimeProvider(Start);
        using var host = Build(clock, o =>
        {
            o.DispatchEnabled = false;
            o.PendingLimit = 100;
            o.ReservedPending = 10;
            o.CriticalGroups = ["essential"];
            o.ReservationReadyLimit = 12;
        });
        await host.StartAsync();
        var s = host.Services.GetRequiredService<SchedulerEngine>();
        var special = await s.RegisterAsync(new("critical", "ab.probe", Group: "essential"));
        for (var i = 0; i < 90; i++) await s.ScheduleAfterAsync<Probe>(TimeSpan.FromDays(1));
        var refused = await Assert.ThrowsAsync<SchedulerValidationException>(() => s.ScheduleAfterAsync<Probe>(TimeSpan.FromDays(1)));
        Assert.Equal("reserved", refused.Code);
        for (var i = 0; i < 10; i++) await s.TriggerNowAsync(special.Id);
        Assert.Equal("queue_full", (await Assert.ThrowsAsync<SchedulerValidationException>(() => s.TriggerNowAsync(special.Id))).Code);
        clock.Advance(TimeSpan.FromDays(1));
        await UntilAsync(async () => (await s.GetSnapshotAsync()).Pending == 12);
        Assert.Equal(88, (await s.GetSnapshotAsync()).Delayed);
        Assert.Equal(2, s.ReadHealth().Rejected);
        await host.StopAsync();
    }

    /// <summary>改期必须通过乐观并发控制，重放同一命令只取得第一次的回执。</summary>
    /// <returns>校验旧的唤醒不会提前执行。</returns>
    [Fact]
    public async Task MovesOnlyWaitingOrdersAndRechecksScope()
    {
        var clock = new FakeTimeProvider(Start);
        using var host = Build(clock);
        await host.StartAsync();
        var s = host.Services.GetRequiredService<SchedulerEngine>();
        var id = await s.ScheduleBusinessAsync<Probe>(new("订单", "SO-20261218-001"), Start.AddMinutes(30), new { v = 1 }, Guid.NewGuid());
        var command = new ReservationCommand(Guid.NewGuid(), 1, Start.AddMinutes(45), "延长支付时间");
        var receipt = await s.ChangeReservationAsync(id, command);
        Assert.Equal(receipt, await s.ChangeReservationAsync(id, command));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => s.ChangeReservationAsync(id, command with { CommandId = Guid.NewGuid() }));
        clock.Advance(TimeSpan.FromMinutes(31));
        var plan = Assert.Single((await s.DelayedPlansAsync(new(Search: "SO-20261218-001"))).Items);
        Assert.Equal(Start.AddMinutes(45), plan.ScheduledAtUtc);
        Assert.Equal(Start.AddMinutes(30), plan.OriginalDueAtUtc);
        using (SchedulerAccess.Enter(new("other", ["private"], ["execute"])))
        {
            Assert.Empty((await s.DelayedPlansAsync(new(Search: "订单"))).Items);
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => s.ChangeReservationAsync(id, command));
        }
        await s.ChangeReservationAsync(id, new(Guid.NewGuid(), 2, null, "已付款"));
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(ExecutionStatus.Cancelled, (await s.GetExecutionAsync(id))!.Status);
        await host.StopAsync();
    }

    /// <summary>未入队目标跨重启恢复，首次发布后增加的订阅不能收到旧消息。</summary>
    /// <returns>校验事件幂等、内容冲突和满队列重试。</returns>
    [Fact]
    public async Task RetriesOnlyTheUnacceptedSubscription()
    {
        var clock = new FakeTimeProvider(Start);
        var store = new MemorySchedulerStore();
        var id = Guid.NewGuid();
        var data = new { orderId = 42 };
        static void Configure(SchedulerOptions o) { o.PendingLimit = 1; o.DispatchEnabled = false; }
        using (var first = Build(clock, Configure, store))
        {
            await first.StartAsync();
            var s = first.Services.GetRequiredService<IScheduler>();
            foreach (var key in new[] { "a", "b" }) await s.RegisterAsync(new(key, "ab.probe"), TriggerDefinition.OnEvent("paid"));
            var receipt = await s.PublishReliableEventAsync("paid", id, data);
            var accepted = Assert.Single(receipt.Targets, x => x.State == "Accepted");
            Assert.Single(receipt.Targets, x => x.State == "Pending");
            await s.RegisterAsync(new("c", "ab.probe"), TriggerDefinition.OnEvent("paid"));
            await s.CancelExecutionAsync(accepted.ExecutionId!.Value);
            await first.StopAsync();
        }
        clock.Advance(TimeSpan.FromMinutes(1));
        using var next = Build(clock, Configure, store);
        await next.StartAsync();
        var scheduler = next.Services.GetRequiredService<IScheduler>();
        await UntilAsync(async () => (await scheduler.GetEventDeliveryAsync(id))!.Targets.All(t => t.State == "Accepted"));
        Assert.Equal(2, (await scheduler.PublishReliableEventAsync("paid", id, data)).Targets.Length);
        Assert.Equal(2, (await scheduler.GetHistoryAsync()).Count);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => scheduler.PublishReliableEventAsync("paid", id, new { orderId = 43 }));
        await next.StopAsync();
    }

    /// <summary>显式启用有限去重期限时，已退休凭据仍须保证在承诺期内幂等。</summary>
    /// <returns>校验超限拒绝、到期回收和重新开放。</returns>
    [Fact]
    public async Task RetiredKeysKeepTheirGuaranteeUntilExpiry()
    {
        var store = new MemorySchedulerStore();
        var clock = new FakeTimeProvider(Start);
        using var host = Build(clock, o => { o.MemoryKeyLimit = 1; o.RetiredKeyDays = 2; }, store);
        await host.StartAsync();
        var s = host.Services.GetRequiredService<SchedulerEngine>();
        var request = Guid.NewGuid();
        var due = Start.AddDays(10);
        var id = await s.ScheduleAtAsync<Probe>(due, requestId: request);
        await s.CancelExecutionAsync(id);
        Assert.Equal("Limited", s.ReadHealth().State);
        Assert.Equal(1, await store.PruneAsync(Start.AddHours(1), 10, default));
        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(id, await s.ScheduleAtAsync<Probe>(due, requestId: request));
        var refused = await Assert.ThrowsAsync<SchedulerValidationException>(() => s.ScheduleAtAsync<Probe>(due));
        Assert.Equal("memory_keys", refused.Code);
        clock.Advance(TimeSpan.FromDays(2));
        await store.PruneAsync(clock.GetUtcNow(), 10, default);
        Assert.Equal("Ready", s.ReadHealth().State);
        Assert.NotEqual(id, await s.ScheduleAtAsync<Probe>(due, requestId: request));
        await host.StopAsync();
    }

    /// <summary>批量错过补偿和成功依赖不能在一个事务内重复使用最后一份去重容量。</summary>
    /// <param name="dependencies">区分同秒到期和同一父任务派生多个依赖的情况。</param>
    /// <returns>受理上限固定，原执行可完成，调度器仍能响应。</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HoldsMemoryBudgetAcrossFanout(bool dependencies)
    {
        var clock = new FakeTimeProvider(Start);
        using var host = Build(clock, o => o.MemoryKeyLimit = 2);
        await host.StartAsync();
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        if (dependencies)
        {
            var parent = await engine.RegisterAsync(new("parent", "ab.probe"));
            for (var i = 0; i < 4; i++)
                await engine.RegisterAsync(new($"child-{i}", "ab.probe"), TriggerDefinition.AfterSuccess("parent"));
            await engine.TriggerNowAsync(parent.Id);
        }
        else
        {
            await engine.RegisterAsync(new("timer", "ab.probe"), TriggerDefinition.Rate(1, Start.AddSeconds(1))
                with { Misfire = MisfirePolicy.FireLimited, CatchUpLimit = 10 });
            clock.Advance(TimeSpan.FromMinutes(5));
        }
        await UntilAsync(async () => (await engine.GetHistoryAsync()).Count(x => x.IsTerminal) >= 2);
        Assert.Equal(2, engine.ReadHealth().MemoryKeys);
        Assert.Equal(2, (await engine.GetHistoryAsync()).Count);
        Assert.Equal("Limited", engine.ReadHealth().State);
        await host.StopAsync();
    }

    /// <summary>自动分层必须同时满足维护时间窗与实际调度空闲，冷数据到期从写入归档后才计时。</summary>
    /// <returns>验证让位期间的热数据、执行日志、冷数据期限和请求凭据。</returns>
    [Fact]
    public async Task TiersOnlyWhenIdleAndAuditsColdExpiry()
    {
        var store = new MemorySchedulerStore();
        var clock = new FakeTimeProvider(Start.AddHours(12));
        using var host = Build(clock, o =>
        {
            o.AutomaticTiering = true;
            o.MaintenanceTimeZone = "UTC";
            o.MaintenanceWindowStart = new(23, 0);
            o.MaintenanceWindowEnd = new(2, 0);
            o.DispatchEnabled = false;
        }, store);
        await host.StartAsync();
        var s = host.Services.GetRequiredService<SchedulerEngine>();
        var job = await s.RegisterAsync(new("idle", "ab.probe"));
        var id = await s.TriggerNowAsync(job.Id);
        var key = (await s.CancelExecutionAsync(id)).FireKey;
        var waiting = await s.TriggerNowAsync(job.Id);
        clock.Advance(TimeSpan.FromDays(8));
        await UntilAsync(async () => (await s.MaintenanceAsync()).DeferredReason?.Contains("时间窗") == true);
        clock.Advance(TimeSpan.FromHours(12));
        await UntilAsync(async () => (await s.MaintenanceAsync()).DeferredReason?.Contains("清空") == true);
        Assert.NotNull(await s.GetExecutionAsync(id));
        var preview = await s.PreviewMaintenanceAsync(new(HistoryCategory.Other, 7, true));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => s.CleanAsync(preview.Id));
        Assert.Empty(await store.ReadManagementAsync(new(Action: "数据归档"), default));
        await s.CancelExecutionAsync(waiting);
        clock.Advance(TimeSpan.FromMinutes(1));
        await UntilAsync(async () => (await s.MaintenanceAsync()).Runs.Count == 1);
        var first = (await s.MaintenanceAsync()).Runs[0];
        Assert.True(first.Automatic && first.Success);
        Assert.Null(await s.GetExecutionAsync(id));
        Assert.NotNull(await store.ArchivedAsync(id, default));
        var logs = await store.ReadManagementAsync(new(Action: "数据归档", Target: first.RunId), default);
        Assert.Equal(2, logs.Length);
        Assert.Contains("已归档 1 条", logs[0].Reason);
        Assert.Contains("executions → archive", logs[0].Reason);
        Assert.Contains("开始", logs[1].Reason);
        Assert.True(logs[0].Operation!.Automatic);
        Assert.Null(logs[1].Operation!.ElapsedMs);
        Assert.Equal(1, logs[0].Operation!.Tables.Single(x => x.Category == HistoryCategory.Other).Rows);
        clock.Advance(TimeSpan.FromDays(89));
        await UntilAsync(async () => (await s.MaintenanceAsync()).Runs.Count == 2);
        Assert.NotNull(await store.ArchivedAsync(id, default));
        clock.Advance(TimeSpan.FromDays(2));
        await UntilAsync(async () => (await s.MaintenanceAsync()).Runs.Count == 3);
        Assert.Null(await store.ArchivedAsync(id, default));
        Assert.Equal(id, await store.ResolveAsync(key, default));
        Assert.Empty(await store.ReadManagementAsync(new(Target: first.RunId) { OperationsOnly = true }, default));
        await host.StopAsync();
    }

    /// <summary>验证运营日志、管理审计和采样在不同保留期下独立回收。</summary>
    /// <returns>内存集合和持久化表保持相同边界。</returns>
    [Fact]
    public Task MemoryMaintenanceLogBoundaries() => CheckLogRetentionAsync(new MemorySchedulerStore());

    /// <summary>验证独立日志表的过期索引与同表分类过滤，不修改在用的渠道状态。</summary>
    /// <returns>各个截止时间之前和之后的分表结果。</returns>
    [Fact, Trait("Category", "MySql")]
    public Task MySqlMaintenanceLogBoundaries() => CheckLogRetentionAsync(new MySqlSchedulerStore(Database));

    // 独立使用较早的时钟，以免影响测试库其他用例创建的配置版本和告警。
    private static async Task CheckLogRetentionAsync(ISchedulerStore store)
    {
        var history = (IManagementHistory)store;
        var clock = new FakeTimeProvider(Start.AddYears(-34));
        using var host = Build(clock, store: store);
        await host.StartAsync();
        var scheduler = host.Services.GetRequiredService<SchedulerEngine>();
        var target = Guid.NewGuid();
        await scheduler.AuditAsync("空间基线", target, true, "{}");
        await scheduler.AuditAsync("渠道开关", target, true, "暂停");
        await scheduler.AuditAsync("更新策略", target, true);
        clock.Advance(TimeSpan.FromDays(8));
        var sample = await scheduler.PreviewMaintenanceAsync(new(HistoryCategory.SpaceSamples, 7));
        var run = await scheduler.CleanAsync(sample.Id);
        Assert.DoesNotContain(await history.ReadManagementAsync(new(Target: target), default), x => x.Action == "空间基线");
        var filter = new ManagementFilter(Target: run.RunId) { OperationsOnly = true };
        var first = await history.ReadManagementAsync(filter, default);
        Assert.Equal(2, first.Length);
        Assert.Equal(HistoryCategory.SpaceSamples, Assert.Single(first[0].Operation!.Tables).Category);
        Assert.Equal(2, (await history.ReadManagementAsync(new(Target: run.RunId), default)).Length);
        clock.Advance(TimeSpan.FromDays(7));
        Assert.Equal(0, (await scheduler.PreviewMaintenanceAsync(new(HistoryCategory.Audit, 30))).Item.Count);
        await scheduler.PruneHistoryAsync(7, false, category: HistoryCategory.OperationLogs);
        Assert.Equal(2, (await history.ReadManagementAsync(filter, default)).Length);
        clock.Advance(TimeSpan.FromSeconds(1));
        await scheduler.PruneHistoryAsync(7, false, category: HistoryCategory.OperationLogs);
        Assert.Empty(await history.ReadManagementAsync(filter, default));
        Assert.Equal(2, (await history.ReadManagementAsync(new(Target: target), default)).Length);
        await scheduler.PruneHistoryAsync(14, false, category: HistoryCategory.Audit);
        var protectedRow = Assert.Single(await history.ReadManagementAsync(new(Target: target), default));
        Assert.Equal("渠道开关", protectedRow.Action);
        Assert.NotEmpty(await history.ReadManagementAsync(new(Action: "数据清理") { OperationsOnly = true }, default));
        await host.StopAsync();
    }

    /// <summary>故意锁住一条过期热记录，确认归档等待不会占住单写者，并验证时钟和冷数据同步回收。</summary>
    /// <returns>核对独立连接、主表、冷表、去重键和审计结果。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task ArchiveLockDoesNotBlockSchedulerAndColdExpiryKeepsKeys()
    {
        var store = new MySqlSchedulerStore(Database);
        var clock = new FakeTimeProvider(Start.AddYears(-23));
        using var host = Build(clock, store: store);
        await host.StartAsync();
        var s = host.Services.GetRequiredService<SchedulerEngine>();
        var job = await s.RegisterAsync(new($"tier-{Guid.NewGuid():N}", "ab.probe"));
        var id = await s.TriggerNowAsync(job.Id);
        await UntilAsync(async () => (await s.GetExecutionAsync(id))?.Status == ExecutionStatus.Succeeded);
        var key = (await s.GetExecutionAsync(id))!.FireKey;
        clock.Advance(TimeSpan.FromDays(10));
        var preview = await s.PreviewMaintenanceAsync(new(HistoryCategory.Success, 7, true));
        Assert.Equal(1, preview.Item.Count);
        await using var db = new MySqlConnection(Database);
        await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync();
        using var hold = new MySqlCommand("SELECT id FROM es_executions WHERE id=@id FOR UPDATE", db, tx);
        hold.Parameters.AddWithValue("@id", id.ToString("N"));
        Assert.NotNull(await hold.ExecuteScalarAsync());
        var cleaning = s.CleanAsync(preview.Id);
        await Task.Delay(100);
        Assert.False(cleaning.IsCompleted);
        await s.GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(1));
        await tx.RollbackAsync();
        var run = await cleaning;
        Assert.Equal(1, run.Items.Single().Count);
        Assert.Null(await s.GetExecutionAsync(id));
        Assert.NotNull(await store.ArchivedAsync(id, default));
        var audit = await store.ReadManagementAsync(new(Action: "数据归档", Target: run.RunId), default);
        Assert.Equal(2, audit.Length);
        Assert.Contains(audit, e => e.Reason!.Contains("es_executions → es_archive 已归档 1 条"));
        var details = audit[0].Operation!;
        Assert.Equal(1, details.Batches);
        Assert.Equal("es_archive", Assert.Single(details.Tables).Destination);
        Assert.Equal(run.StartedAtUtc, details.StartedAtUtc);
        using var counts = new MySqlCommand("""
            SELECT (SELECT COUNT(*) FROM es_operation_logs WHERE run_id=@run),
                   (SELECT COUNT(*) FROM es_management WHERE target=@run)
            """, db);
        counts.Parameters.AddWithValue("@run", run.RunId!.Value.ToString("N"));
        await using (var check = await counts.ExecuteReaderAsync())
        {
            Assert.True(await check.ReadAsync());
            Assert.Equal(2, check.GetInt64(0));
            Assert.Equal(0, check.GetInt64(1));
        }
        using var age = new MySqlCommand(
            "UPDATE es_archive_clock SET archived_at=@archiveTime WHERE id=@id", db);
        age.Parameters.AddWithValue("@id", id.ToString("N"));
        age.Parameters.AddWithValue("@archiveTime", clock.GetUtcNow().AddDays(-91).UtcDateTime);
        Assert.Equal(1, await age.ExecuteNonQueryAsync());
        var cold = await s.PreviewMaintenanceAsync(new(HistoryCategory.ArchiveCopies, 90));
        Assert.Equal(1, (await s.CleanAsync(cold.Id)).Items.Single().Count);
        Assert.Null(await store.ArchivedAsync(id, default));
        await host.StopAsync();
        await store.OpenAsync(default);
        Assert.Equal(id, await store.ResolveAsync(key, default));
        await store.DisposeAsync();
    }

    /// <summary>在隔离测试库验证归档删除和去重凭据回收处于同一所有权事务。</summary>
    /// <returns>仅回收显式设置了保留期且已过期的凭据。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task ExpiresRetiredMySqlKeysOnlyAfterDeadline()
    {
        // 用早于其他用例的时刻限定历史清理范围，只对这条凭据模拟时间经过。
        var clock = new FakeTimeProvider(Start.AddYears(-21));
        await using var store = new MySqlSchedulerStore(Database);
        using var host = Build(clock, o => { o.DispatchEnabled = false; o.RetiredKeyDays = 1; }, store);
        await host.StartAsync();
        var engine = host.Services.GetRequiredService<IScheduler>();
        var id = await engine.ScheduleAtAsync<Probe>(Start, jobKey: $"expiry-{Guid.NewGuid():N}");
        var key = (await engine.CancelExecutionAsync(id)).FireKey;
        await host.StopAsync();
        await store.OpenAsync(default);
        var cutoff = clock.GetUtcNow().AddMinutes(1);
        Assert.Equal(1, await store.MaintainAsync(cutoff, 1, HistoryCategory.Other, false, default));
        Assert.Equal(id, await store.ResolveAsync(key, default));
        Assert.Null(await store.FindExecutionAsync(id, default));
        await using var db = new MySqlConnection(Database);
        await db.OpenAsync();
        using var expire = new MySqlCommand(
            "UPDATE es_key_expiry SET expires_at=UTC_TIMESTAMP(6)-INTERVAL 1 SECOND WHERE fire_key=@key", db);
        expire.Parameters.AddWithValue("@key", key);
        Assert.Equal(1, await expire.ExecuteNonQueryAsync());
        Assert.Equal(0, await store.MaintainAsync(cutoff, 1, HistoryCategory.Other, false, default));
        Assert.Null(await store.ResolveAsync(key, default));
    }

    /// <summary>旧连接断开后已有其他主节点接管，即便该节点已经退出，旧内存快照也不能重新写入。</summary>
    /// <returns>验证拒绝跨世代恢复，以及失败连接立即释放独占锁。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task StopsOldWriterAfterAnotherOwnerHasTakenOver()
    {
        await using var original = new MySqlSchedulerStore(Database, new() { ReconnectAttempts = 2 });
        await original.OpenAsync(default);
        await using var db = new MySqlConnection(Database);
        await db.OpenAsync();
        using var owner = new MySqlCommand("SELECT session_id FROM es_owner WHERE slot=1 AND epoch=@epoch", db);
        owner.Parameters.AddWithValue("@epoch", original.Owner!.Epoch);
        var session = Convert.ToInt64(await owner.ExecuteScalarAsync());
        Assert.True(session > 0 && session != db.ServerThread);
        using var close = new MySqlCommand("KILL CONNECTION @session", db);
        close.Parameters.AddWithValue("@session", session);
        await close.ExecuteNonQueryAsync();
        await using (var successor = new MySqlSchedulerStore(Database))
            await successor.OpenAsync(default);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => original.HeartbeatAsync(default));
        Assert.Contains("其他节点接管", error.Message);
        await using var next = new MySqlSchedulerStore(Database);
        await next.OpenAsync(default);
        Assert.True(next.Owner!.Epoch > original.Owner.Epoch);
    }

    /// <summary>在独立 MySQL 中提交和回滚业务事务，模拟投递确认丢失，并按小页重启。</summary>
    /// <returns>证明业务元数据、正文、旧期限和去重键都能恢复。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task RecoversOrderAfterLostReceiptAndDatabaseDisconnect()
    {
        var now = DateTimeOffset.UtcNow;
        var clock = new FakeTimeProvider(now);
        var key = "outbox-" + Guid.NewGuid().ToString("N");
        var request = Guid.NewGuid();
        var business = new BusinessReference("order", key);
        var command = new { orderId = key };
        var due = now.AddMinutes(30);
        MySqlSchemaOptions options = new() { RecoveryPageSize = 3, ReconnectAttempts = 2 };
        Guid booked;
        await using var db = new MySqlConnection(Database);
        await db.OpenAsync();
        using (var first = Build(clock, store: new MySqlSchedulerStore(Database, options)))
        {
            await first.StartAsync();
            var engine = first.Services.GetRequiredService<SchedulerEngine>();
            var box = new JobOrbitOutbox<Probe>(Database, key, engine, NullLogger<JobOrbitOutbox<Probe>>.Instance);
            await box.EnsureSchemaAsync();
            await using (var tx = await db.BeginTransactionAsync())
            {
                await box.EnqueueAsync(tx, request, business, due, command);
                await tx.RollbackAsync();
            }
            Assert.Empty(await box.FindAsync(key));
            await using (var tx = await db.BeginTransactionAsync())
            {
                await box.EnqueueAsync(tx, request, business, due, command);
                await tx.CommitAsync();
            }
            booked = await engine.ScheduleBusinessAsync<Probe>(business, due, command, request, key);
            Assert.Equal(1, await box.DeliverBatchAsync());
            var receipt = Assert.Single(await box.FindAsync(key));
            Assert.Equal(booked, receipt.ExecutionId);
            Assert.Equal("Scheduled", receipt.State);
            var alreadyPaid = new JobOrbitOutbox<Probe>(Database, key, engine,
                NullLogger<JobOrbitOutbox<Probe>>.Instance, (_, _) => Task.FromResult(false));
            var paid = key + "-paid";
            var paidId = Guid.NewGuid();
            await using (var tx = await db.BeginTransactionAsync())
            {
                await alreadyPaid.EnqueueAsync(tx, paidId, new("order", paid), due, command);
                await tx.CommitAsync();
            }
            // 调度器已提交，但进程在写回回执前中断。恢复时订单已支付，必须撤销原预约。
            var orphan = await engine.ScheduleBusinessAsync<Probe>(new("order", paid), due, command, paidId, key);
            Assert.Equal(1, await alreadyPaid.DeliverBatchAsync());
            Assert.Equal(ExecutionStatus.Cancelled, (await engine.GetExecutionAsync(orphan))!.Status);
            Assert.Equal(orphan, Assert.Single(await box.FindAsync(paid)).ExecutionId);
            Assert.Equal("Cancelled", Assert.Single(await box.FindAsync(paid)).State);
            var message = await engine.RegisterAsync(new(key + ".event", "ab.probe"), TriggerDefinition.OnEvent(key));
            var outcome = await engine.PublishReliableEventAsync(key, request, command);
            Assert.Equal(message.Id, Assert.Single(outcome.Targets).JobId);
            for (var i = 0; i < 11; i++)
                await engine.ScheduleAtAsync<Probe>(due.AddHours(1), new { orderId = i }, jobKey: key);
            await first.StopAsync();
        }
        using var second = Build(clock, store: new MySqlSchedulerStore(Database, options));
        var timer = Stopwatch.StartNew();
        await second.StartAsync();
        var s = second.Services.GetRequiredService<SchedulerEngine>();
        output.WriteLine($"恢复耗时 {timer.ElapsedMilliseconds} ms，休眠 {s.ReadHealth().ColdReservations}");
        Assert.True(s.ReadHealth().ColdReservations >= 12);
        Assert.Single((await s.GetEventDeliveryAsync(request))!.Targets);
        Assert.Contains("orderId", (await s.GetExecutionAsync(booked))!.Snapshot.PayloadJson);
        var other = (await s.DelayedPlansAsync(new(Search: key))).Items.Single(x => x.Id == booked);
        Assert.Equal(due, other.ScheduledAtUtc);
        var items = (await s.DelayedPlansAsync(new(JobId: other.JobId))).Items;
        Assert.Equal(12, items.Length);
        await s.CancelExecutionAsync(items[^1].Id);
        await s.ChangeReservationAsync(booked, new(Guid.NewGuid(), other.Version, due.AddMinutes(1), "延长支付"));
        // 只断开此测试库刚启动的调度器会话，其他实例不受影响。
        var store = (MySqlSchedulerStore)second.Services.GetRequiredService<ISchedulerStore>();
        var epoch = store.Owner!.Epoch;
        using var owner = new MySqlCommand("SELECT session_id FROM es_owner WHERE slot=1 AND epoch=@epoch", db);
        owner.Parameters.AddWithValue("@epoch", epoch);
        var session = Convert.ToInt64(await owner.ExecuteScalarAsync());
        Assert.True(session > 0);
        Assert.NotEqual(db.ServerThread, session);
        using var disconnect = new MySqlCommand("KILL CONNECTION @session", db);
        disconnect.Parameters.AddWithValue("@session", session);
        await disconnect.ExecuteNonQueryAsync();
        await store.HeartbeatAsync(default);
        Assert.True(store.Owner!.Epoch > epoch);
        clock.Advance(TimeSpan.FromMinutes(31));
        await UntilAsync(async () => (await s.GetExecutionAsync(booked))!.IsTerminal);
        Assert.Equal(ExecutionStatus.Succeeded, (await s.GetExecutionAsync(booked))!.Status);
        foreach (var item in items.Skip(1)) await s.CancelExecutionAsync(item.Id);
        await second.StopAsync();
    }
}
