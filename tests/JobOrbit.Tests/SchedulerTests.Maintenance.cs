using JobOrbit.Persistence.MySql;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>使用真实调度宿主、虚拟时钟和隔离存储验证维护计划与受保护记录。</summary>
public sealed partial class SchedulerTests
{
    /// <summary>手动预览按当时的时间截断，不能被其他人消费或用于二次清理。</summary>
    /// <returns>校验预览不改数据、归档、截止点、操作者和重放保护。</returns>
    [Fact]
    public async Task MaintenancePreviewLocksOwnerAndCutoff()
    {
        var store = new MemorySchedulerStore();
        await using var h = await Harness.StartAsync(store);
        var engine = (SchedulerEngine)h.S;
        var job = await engine.RegisterAsync(Job("manual-clean"));
        var first = await engine.TriggerNowAsync(job.Id);
        await h.WaitId(first, e => e.IsTerminal);
        h.Clock.Advance(TimeSpan.FromMinutes(3));
        var second = await engine.TriggerNowAsync(job.Id);
        await h.WaitId(second, e => e.IsTerminal);
        h.Clock.Advance(TimeSpan.FromDays(1));
        var ticket = await engine.PreviewMaintenanceAsync(new(HistoryCategory.Success, 1, true));
        Assert.Equal(1, ticket.Item.Count);
        Assert.NotNull(await engine.GetExecutionAsync(first));
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        using (SchedulerAccess.Enter(new("another", ["*"], ["delete"])))
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.CleanAsync(ticket.Id));
        var run = await engine.CleanAsync(ticket.Id);
        Assert.Equal(1, Assert.Single(run.Items).Count);
        Assert.NotNull(await store.ArchivedAsync(first, default));
        var after = (await store.ReadInventoryAsync(default)).Tables.ToDictionary(t => t.Name, t => t.Rows);
        Assert.Equal(1, after["executions"]);
        Assert.Equal(1, after["archive"]);
        Assert.Equal(2, after["fire_keys"]);
        Assert.Null(await engine.GetExecutionAsync(first));
        Assert.NotNull(await engine.GetExecutionAsync(second));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.CleanAsync(ticket.Id));
        var expired = await engine.PreviewMaintenanceAsync(new(HistoryCategory.Success, 1));
        h.Clock.Advance(TimeSpan.FromMinutes(11));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.CleanAsync(expired.Id));
        Assert.NotNull(await engine.GetExecutionAsync(second));
    }

    /// <summary>关闭时保持休眠，在线启用后按时执行，停用后后续轮次不能继续清理。</summary>
    /// <returns>检验保留天数边界、重启后策略及清理记录。</returns>
    [Fact]
    public async Task RetentionReschedulesAndPersistsIndependently()
    {
        var store = new MemorySchedulerStore();
        await using (var h = await Harness.StartAsync(store))
        {
            var engine = (SchedulerEngine)h.S;
            var job = await engine.RegisterAsync(Job("auto-clean"));
            var id = await engine.TriggerNowAsync(job.Id);
            await h.WaitId(id, e => e.IsTerminal);
            h.Clock.Advance(TimeSpan.FromDays(2));
            var initial = await engine.MaintenanceAsync();
            Assert.Null(initial.NextAtUtc);
            Assert.NotNull(await engine.GetExecutionAsync(id));
            var policy = initial.Policy with { Enabled = true, Success = 1, IntervalHours = 2 };
            var saved = await engine.ChangeMaintenanceAsync(new(0, policy));
            Assert.Equal(h.Clock.GetUtcNow().AddMinutes(1), saved.NextAtUtc);
            await engine.ChangeSettingsAsync(new(0, Reset: true));
            h.Clock.Advance(TimeSpan.FromMinutes(1));
            await Eventually(async () => (await engine.MaintenanceAsync()).Runs.Count > 0);
            var done = await engine.MaintenanceAsync();
            Assert.Equal(h.Clock.GetUtcNow().AddHours(2), done.NextAtUtc);
            Assert.True(done.Runs[0].Automatic);
            Assert.Null(await engine.GetExecutionAsync(id));
            await engine.ChangeMaintenanceAsync(new(1, policy with { Enabled = false }));
            var later = await engine.TriggerNowAsync(job.Id);
            await h.WaitId(later, e => e.IsTerminal);
            h.Clock.Advance(TimeSpan.FromDays(3));
            Assert.NotNull(await engine.GetExecutionAsync(later));
        }
        await using var next = await Harness.StartAsync(store);
        var state = await ((SchedulerEngine)next.S).MaintenanceAsync();
        Assert.Equal(2, state.Version);
        Assert.Equal(1, state.Policy.Success);
        Assert.False(state.Policy.Enabled);
        Assert.Single(state.Runs);
    }

    /// <summary>拦截无效范围、越权请求、非法归档、无条件删除和过期策略版本。</summary>
    /// <returns>断言只有有效且获授权的策略写入成功。</returns>
    [Fact]
    public async Task MaintenanceRequiresSpecificCategoriesAndPermissions()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var p = (await engine.MaintenanceAsync()).Policy;
        foreach (var rule in new[] { p with { Enabled = true }, p with { Alerts = -1 }, p with { IntervalHours = 169 }, p with { Audit = 36501 },
            p with { OperationLogs = -1 }, p with { SpaceSamples = 36501 } })
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeMaintenanceAsync(new(0, rule)));
        foreach (var request in new MaintenanceRequest[] { new(HistoryCategory.All, 1), new(HistoryCategory.Alerts, 0),
            new(HistoryCategory.Logs, 1, true), new(HistoryCategory.Alerts, 1, true) })
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.PreviewMaintenanceAsync(request));
        using (SchedulerAccess.Enter(new("viewer", ["*"], ["audit"])))
        {
            Assert.Empty((await engine.MaintenanceAsync()).Runs);
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => engine.ChangeMaintenanceAsync(new(0, p)));
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => engine.PreviewMaintenanceAsync(new(HistoryCategory.Audit, 1)));
        }
        using (SchedulerAccess.Enter(new("member", ["east"], ["*"])))
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => engine.MaintenanceAsync());
        await engine.ChangeMaintenanceAsync(new(0, p with { Logs = 7 }));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeMaintenanceAsync(new(0, p)));
        Assert.False((await engine.ChangeMaintenanceAsync(new(1, Reset: true))).Overridden);
    }

    /// <summary>内存存储按消息计数，关联确认一并移除，普通审计、近期消息和受保护快照保留。</summary>
    /// <returns>验证内存存储的分类边界。</returns>
    [Fact]
    public Task MemoryMaintenanceRemovesOnlyExpiredMessages() => CheckMessageRetentionAsync(new MemorySchedulerStore());

    /// <summary>MySQL 与内存保持相同的消息清理边界，使用真实事务核对关联记录。</summary>
    /// <returns>验证 MySQL 保留策略及其持久化。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task MySqlMaintenanceRemovesOnlyExpiredMessages()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL")!;
        await CheckMessageRetentionAsync(new MySqlSchedulerStore(connection));
        await using var restarted = await Harness.StartAsync(new MySqlSchedulerStore(connection));
        var engine = (SchedulerEngine)restarted.S;
        var state = await engine.MaintenanceAsync();
        Assert.Equal(45, state.Policy.Alerts);
        Assert.Equal(HistoryCategory.Alerts, state.Runs[0].Items[0].Category);
        await engine.ChangeMaintenanceAsync(new(state.Version, Reset: true));
    }

    // 使用测试库的独立消息标识检查父子记录，不依赖其他测试创建的告警总数。
    private static async Task CheckMessageRetentionAsync(ISchedulerStore store)
    {
        await using var h = await Harness.StartAsync(store);
        var engine = (SchedulerEngine)h.S;
        var provider = (IManagementHistory)store;
        var initial = await engine.MaintenanceAsync();
        await engine.ChangeMaintenanceAsync(new(initial.Version, initial.Policy with { Alerts = 45, Enabled = false }));
        var inventory = Assert.IsAssignableFrom<IMaintenanceInventory>(store);
        var before = (await inventory.ReadInventoryAsync(default)).Tables.ToDictionary(t => t.Name, t => t.Rows);
        var management = store is MySqlSchedulerStore ? "es_management" : "management";
        if (store is MySqlSchedulerStore)
        {
            Assert.Equal(16, before.Count);
            Assert.Equal(MySqlSchemaManager.CurrentVersion, before["es_schema_history"]);
            Assert.Contains("es_standby", before.Keys);
            Assert.DoesNotContain("execution_logs_sample", before.Keys);
        }
        var target = Guid.NewGuid();
        await engine.AuditAsync("告警", target, true, "{}");
        // 表行数包括新消息和受保护的数据，与只统计过期消息的清理预览口径不同。
        var snapshot = await inventory.ReadInventoryAsync(default);
        Assert.Equal(before[management] + 1, snapshot.Tables.Single(t => t.Name == management).Rows);
        var message = Assert.Single(await provider.ReadManagementAsync(new(Target: target), default));
        await engine.AuditAsync("保留审计", target, true);
        h.Clock.Advance(TimeSpan.FromDays(2));
        await engine.AuditAsync("告警确认", message.Id, true);
        await engine.AuditAsync("告警", target, true, "{}");
        var preview = await engine.PreviewMaintenanceAsync(new(HistoryCategory.Alerts, 1));
        Assert.True(preview.Item.Count > 0);
        var result = await engine.CleanAsync(preview.Id);
        Assert.Equal(preview.Item.Count, result.Items[0].Count);
        Assert.Empty(await provider.ReadManagementAsync(new(Target: message.Id), default));
        var remaining = await provider.ReadManagementAsync(new(Target: target), default);
        Assert.Single(remaining, e => e.Action == "保留审计");
        Assert.NotEqual(message.Id, Assert.Single(remaining, e => e.Action == "告警").Id);
        var operationFilter = new ManagementFilter(Target: result.RunId) { OperationsOnly = true };
        var rows = await provider.ReadManagementAsync(operationFilter, default);
        Assert.Equal(2, rows.Length);
        Assert.All(rows, entry => Assert.Equal("数据清理", entry.Action));
        Assert.Equal(result.Items[0].Count, Assert.Single(rows[0].Operation!.Tables).Rows);
        Assert.Empty(await provider.ReadManagementAsync(operationFilter with { Revisions = true }, default));
    }
}
