using JobOrbit.Persistence.MySql;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>通过真实的调度邮箱与两种存储验证控制台的事务、权限和重启恢复。</summary>
public sealed partial class SchedulerTests
{
    /// <summary>分组变更需验证双方权限、成员和版本。失败不应造成部分迁移。</summary>
    /// <returns>分组、任务历史及并发控制的异步断言。</returns>
    [Fact]
    public async Task GroupsRequireExactMembershipAndKeepVersions()
    {
        await using var h = await Harness.StartAsync(configure: o => o.WorkerGroups.Add("quota", new() { MaxConcurrency = 1 }));
        var engine = (SchedulerEngine)h.S;
        var a = await engine.RegisterAsync(Job("member-a"));
        var b = await engine.RegisterAsync(Job("member-b"));
        Assert.Equal(1, await engine.ChangeGroupAsync(new("create", 0, "other")));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeGroupAsync(new("remove", 1, "quota")));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeGroupAsync(new("remove", 1, "default")));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeGroupAsync(new("create", 0, "stale")));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeGroupAsync(new("rename", 1, "default", "new", [new(a.Id, 1)])));
        using (SchedulerAccess.Enter(new("east", ["default"], ["view","edit"])))
        {
            Assert.Empty((await engine.GroupsAsync()).Names);
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => engine.ChangeGroupAsync(new("move", 1, "default", "other", [new(a.Id, 1)])));
        }
        await engine.UpdateJobAsync(b.Id, b.Definition with { Owner = "乙" });
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeGroupAsync(new("rename", 1, "default", "new", [new(a.Id, 1),new(b.Id, 1)])));
        Assert.All(await engine.ListJobsAsync(), j => Assert.Equal("default", j.Definition.Group));
        Assert.Equal(2, await engine.ChangeGroupAsync(new("rename", 1, "default", "new", [new(a.Id, 1), new(b.Id, 2)])));
        Assert.All(await engine.ListJobsAsync(), j => Assert.Equal("new", j.Definition.Group));
        Assert.Equal(3, await engine.ChangeGroupAsync(new("move", 2, "new", "other", [new(a.Id, 2)])));
        Assert.Equal(new[] { "other", "new", "default" }, (await engine.RevisionsAsync(a.Id, default)).Select(x => x.Definition.Group));
        Assert.Equal(4, await engine.ChangeGroupAsync(new("move", 3, "new", "other", [new(b.Id, 3)])));
        Assert.Equal(5, await engine.ChangeGroupAsync(new("remove", 4, "new")));
        Assert.Equal("other", Assert.Single((await engine.GroupsAsync()).Names));
    }

    /// <summary>运行覆盖与目录独立版本化。验证非法值、陈旧请求、权限和重启恢复。</summary>
    /// <returns>覆盖值恢复宿主默认配置后的断言。</returns>
    [Fact]
    public async Task RuntimeOverridesSurviveRestartAndCanReset()
    {
        var store = new MemorySchedulerStore();
        var limits = new RuntimeLimits(21, 5, 3, 0, true);
        await using (var h = await Harness.StartAsync(store))
        {
            var engine = (SchedulerEngine)h.S;
            using (SchedulerAccess.Enter(new("audit", ["*"], ["view", "audit"])))
            {
                Assert.False((await engine.SettingsAsync()).Overridden);
                await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => engine.ChangeSettingsAsync(new(0, limits)));
            }
            using (SchedulerAccess.Enter(new("local", ["default"], ["*"])))
                await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => engine.SettingsAsync());
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeSettingsAsync(new(0)));
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeSettingsAsync(new(0, limits with { DispatchesPerSecond = 100001 })));
            Assert.Equal(limits, (await engine.ChangeSettingsAsync(new(0, limits))).Effective);
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeSettingsAsync(new(0, Reset: true)));
            Assert.Equal(21, (await engine.GetSnapshotAsync()).PendingLimit);
            await engine.ChangeGroupAsync(new("create", 0, "empty"));
        }
        await using var restarted = await Harness.StartAsync(store, configure: o => o.PendingLimit = 10);
        var current = (SchedulerEngine)restarted.S;
        Assert.Equal("empty", Assert.Single((await current.GroupsAsync()).Names));
        Assert.Equal(limits, (await current.SettingsAsync()).Effective);
        var reset = await current.ChangeSettingsAsync(new(1, Reset: true));
        Assert.Equal(10, reset.Effective.PendingLimit);
        Assert.False(reset.Overridden);
    }

    /// <summary>同一时刻的批次也能连续翻页，未限制并发的补跑和早期幂等键都能识别。</summary>
    /// <returns>检查新旧补跑、重复提交、分组迁移和时间相同的分页边界。</returns>
    [Fact]
    public async Task BackfillPageKeepsWholeBatchesAndScopesHistory()
    {
        await using var h = await Harness.StartAsync();
        var engine = (SchedulerEngine)h.S;
        var job = await engine.RegisterAsync(Job("ledger"));
        var day = new DateOnly(2025, 12, 28);
        var plan = new RunPlan(Guid.NewGuid(), FromDate: day, ToDate: day);
        var id = Assert.Single(await engine.RunPlanAsync(job.Id, plan));
        Assert.Equal(id, Assert.Single(await engine.RunPlanAsync(job.Id, plan)));
        var legacy = (await engine.GetExecutionAsync(id))! with { BatchId = null, BatchSize = null };
        Assert.Equal(plan.RequestId, BackfillItem.From(legacy)!.BatchId);
        await engine.TriggerNowAsync(job.Id);
        for (var i = 0; i < BackfillPage.PageSize; i++)
            await engine.RunPlanAsync(job.Id, plan with { RequestId = Guid.NewGuid(), ToDate = day.AddDays(1) });
        var first = await engine.BackfillsAsync();
        Assert.NotNull(first.Before);
        var second = await engine.BackfillsAsync(first.Before);
        Assert.Null(second.Before);
        Assert.Equal(BackfillPage.PageSize, first.Items.Select(i => i.BatchId).Distinct().Count());
        var all = first.Items.Concat(second.Items).ToArray();
        Assert.Equal(51, all.Select(x => x.Id).Distinct().Count());
        Assert.All(all.GroupBy(x => x.BatchId), batch => Assert.Equal(batch.First().Size, batch.Count()));
        await engine.UpdateJobAsync(job.Id, job.Definition with { Group = "other" });
        foreach (var group in new[] { "default", "other" })
        {
            using var scope = SchedulerAccess.Enter(new("viewer", [group], ["view"]));
            Assert.Empty((await engine.BackfillsAsync()).Items);
        }
    }

    /// <summary>过期的备机保留在名册中供排查，但不能抢占仍然持锁的主节点。</summary>
    /// <returns>独立测试库中的超时会话及持锁状态。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task MySqlStaleStandbyDoesNotBecomePrimary()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL")!;
        await using var primary = new MySqlSchedulerStore(connection, new() { NodeName = "owner" });
        await primary.OpenAsync(default);
        await using var db = new MySqlConnector.MySqlConnection(connection);
        await db.OpenAsync();
        // 仅插入本测试连接的等待记录，用数据库时间构造过期边界，避免依赖物理等待。
        using var register = new MySqlConnector.MySqlCommand("""
            INSERT INTO es_standby(session_id,node_name,started_utc,heartbeat_utc)
            VALUES(CONNECTION_ID(),'expired-test',UTC_TIMESTAMP(6)-INTERVAL 1 MINUTE,UTC_TIMESTAMP(6)-INTERVAL 11 SECOND)
            """, db);
        await register.ExecuteNonQueryAsync();
        try
        {
            var nodes = await primary.ReadNodesAsync(default);
            Assert.Contains(nodes, n => n.Name == "expired-test" && n.State == "Stale" && n.Role == "Standby");
            Assert.Equal("NoHeartbeat", Assert.Single(nodes, n => n.Role == "Primary").State);
            await primary.HeartbeatAsync(default);
        }
        finally
        {
            using var remove = new MySqlConnector.MySqlCommand("DELETE FROM es_standby WHERE session_id=CONNECTION_ID()", db);
            await remove.ExecuteNonQueryAsync();
        }
    }

    /// <summary>用独立数据库重启宿主，确认设置和目录落库、补跑按快照分组读取。</summary>
    /// <returns>真实存储对同批执行的可见性和重启后的读写断言。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task MySqlConsolePersistsCatalogSettingsAndBackfills()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL")!;
        var group = "g-" + Guid.NewGuid().ToString("N");
        var plan = new RunPlan(Guid.NewGuid(), FromDate: new(2025,12,1), ToDate: new(2025,12,2));
        await using (var h = await Harness.StartAsync(new MySqlSchedulerStore(connection)))
        {
            var engine = (SchedulerEngine)h.S;
            var versions = await engine.GroupsAsync();
            await engine.ChangeGroupAsync(new("create", versions.Version, group));
            var settings = await engine.SettingsAsync();
            await engine.ChangeSettingsAsync(new(settings.Version, settings.Defaults with { PendingLimit = 77 })
                { Policy = settings.Policy with { NotificationsEnabled = false, AlertCooldownMinutes = 42 } });
            var job = await engine.RegisterAsync(Job(group) with { Group = group });
            foreach (var id in await engine.RunPlanAsync(job.Id, plan)) await h.WaitId(id, e => e.IsTerminal);
        }
        await using var second = await Harness.StartAsync(new MySqlSchedulerStore(connection, new() { Mode = SchemaMode.Validate }));
        var restored = (SchedulerEngine)second.S;
        var saved = await restored.SettingsAsync();
        Assert.Equal(77, saved.Effective.PendingLimit);
        Assert.False(saved.Policy.NotificationsEnabled);
        Assert.Equal(42, saved.Revisions[0].Policy.AlertCooldownMinutes);
        await restored.ChangeSettingsAsync(new(saved.Version, Reset: true));
        Assert.Contains(group, (await restored.GroupsAsync()).Names);
        using var access = SchedulerAccess.Enter(new("member", [group], ["view"]));
        var rows = (await restored.BackfillsAsync()).Items;
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => { Assert.Equal(plan.RequestId, row.BatchId); Assert.True(row.IsTerminal); });
    }
}
