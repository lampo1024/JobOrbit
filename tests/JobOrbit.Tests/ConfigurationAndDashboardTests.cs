using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using JobOrbit;
using JobOrbit.AdminApi;
using JobOrbit.Dashboard;
using JobOrbit.Persistence.MySql;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MySqlConnector;
using Xunit;

namespace JobOrbit.Tests;

public sealed partial class ConfigurationAndDashboardTests
{
    [Fact]
    public async Task ConfigurationBindsAndCodeOverrides()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Scheduler:MaxWorkers"] = "3",
            ["Scheduler:ExecutionLogCapacity"] = "128",
            ["Scheduler:MaxClockWait"] = "00:02:00",
            ["Scheduler:Storage:Provider"] = "Memory"
        }).Build();
        var services = new ServiceCollection();
        services.AddJobOrbit(config, o => o.MaxWorkers = 5);
        await using var provider = services.BuildServiceProvider();
        Assert.Equal(5, provider.GetRequiredService<SchedulerOptions>().MaxWorkers);
        Assert.Equal(128, provider.GetRequiredService<SchedulerOptions>().ExecutionLogCapacity);
        Assert.Equal(TimeSpan.FromMinutes(2), provider.GetRequiredService<SchedulerOptions>().MaxClockWait);
        Assert.IsType<MemorySchedulerStore>(provider.GetRequiredService<ISchedulerStore>());
    }
    [Fact]
    public void ExplicitMySqlWithoutConnectionFails()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Scheduler:Storage:Provider"] = "MySql" }).Build();
        Assert.Throws<ArgumentException>(() => new ServiceCollection().AddJobOrbit(config));
    }
    [Fact]
    public async Task DashboardProtectsShellAssetsAndWrites()
    {
        await using var app = await Start(false);
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/ops/scheduler/")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/ops/scheduler/api/jobs")).StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        var redirect = await client.GetAsync("/ops/scheduler");
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        var html = await client.GetStringAsync("/ops/scheduler/");
        Assert.Contains("id=\"app\"", html);
        var asset = System.Text.RegularExpressions.Regex.Match(html, "(?:src|href)=\"(?:\\./)?(assets/[^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(asset);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ops/scheduler/" + asset)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/ops/scheduler/api/jobs", new { definition = new { key = "test", handlerKey = "noop" } })).StatusCode);
        var session = await client.GetAsync("/ops/scheduler/session");
        session.EnsureSuccessStatusCode();
        var token = await session.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("token").GetString()!);
        client.DefaultRequestHeaders.Add("Cookie", session.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        var result = await client.PostAsJsonAsync("/ops/scheduler/api/jobs", new { definition = new { key = "test", handlerKey = "noop" } });
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        const string settings = "/ops/scheduler/api/settings";
        // 遗漏字段不能默认为零，防止旧面板无意中解除限速或覆盖其他调度策略。
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(settings,
            new { version = 0, limits = new { pendingLimit = 7 } })).StatusCode);
        var saved = await client.PostAsJsonAsync(settings, new SettingsCommand(0, new(7, 1, 3, 0, false)));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var baseline = (await client.GetFromJsonAsync<RuntimeSettings>(settings))!;
        Assert.Equal(7, baseline.Effective.PendingLimit);
        // 新策略也需要完整提交。旧版只写限制时保留现有策略，旧版本不能覆盖后续保存。
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(settings,
            new { version = 1, limits = baseline.Effective, policy = new { dispatchEnabled = false } })).StatusCode);
        var command = new SettingsCommand(1, baseline.Effective)
        {
            Policy = baseline.Policy with { ManualRunsEnabled = false, DispatchEnabled = false, SlowExecutionSeconds = 42 }
        };
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(settings, command)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(settings, command)).StatusCode);
        var current = (await client.GetFromJsonAsync<RuntimeSettings>(settings))!;
        Assert.Equal(2, current.Version);
        Assert.Equal(command.Policy, current.Revisions[0].Policy);
        var snapshot = (await client.GetFromJsonAsync<SchedulerSnapshot>("/ops/scheduler/api/snapshot"))!;
        Assert.False(snapshot.DispatchEnabled);
        Assert.False(snapshot.ManualRunsEnabled);
        var operations = await client.GetFromJsonAsync<JsonElement>("/ops/scheduler/api/operations");
        Assert.Equal(42, operations.GetProperty("slowExecutionSeconds").GetInt32());
    }
    /// <summary>通过真实防伪会话保存策略、预览过期消息和提交删除，重复凭据不能再次执行。</summary>
    /// <returns>检验删除后的状态与管理页面读取的维护记录一致。</returns>
    [Fact]
    public async Task DashboardMaintenanceRequiresAValidPreview()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await Start(false, configure: services => services.AddSingleton<TimeProvider>(clock));
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        await engine.AuditAsync("告警", Guid.NewGuid(), true, "{}");
        clock.Advance(TimeSpan.FromDays(3));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        var session = await client.GetAsync("/ops/scheduler/session");
        var csrf = await session.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Add(csrf.GetProperty("headerName").GetString()!, csrf.GetProperty("token").GetString()!);
        client.DefaultRequestHeaders.Add("Cookie", session.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        const string url = "/ops/scheduler/api/maintenance";
        var state = (await client.GetFromJsonAsync<MaintenanceStatus>(url))!;
        var inventory = (await client.GetFromJsonAsync<MaintenanceInventory>(url + "/tables"))!;
        Assert.Contains(inventory.Tables, t => t.Name == "management" && t.Rows > 0);
        Assert.Contains(inventory.Tables, t => t.Name == "executions" && t.Rows == 0);
        var command = new MaintenanceCommand(state.Version, state.Policy with
        {
            Alerts = 2, Audit = 45, OperationLogs = 90, SpaceSamples = 30, ArchiveCopies = 120
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(url + "/policy", command)).StatusCode);
        var response = await client.PostAsJsonAsync(url + "/preview", new MaintenanceRequest(HistoryCategory.Alerts, 2));
        var preview = (await response.Content.ReadFromJsonAsync<MaintenancePreview>())!;
        Assert.Equal(1, preview.Item.Count);
        var path = url + "/clean/" + preview.Id;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(path, null)).StatusCode);
        var updated = (await client.GetFromJsonAsync<MaintenanceStatus>(url))!;
        Assert.Equal(command.Policy, updated.Policy);
        var run = Assert.Single(updated.Runs);
        Assert.Equal("test-admin", run.Actor);
        Assert.Equal(1, Assert.Single(run.Items).Count);
        Assert.False(updated.Running);
    }

    /// <summary>模拟浏览器在首次提交后刷新，另一请求能读取运行快照，服务端只完成一次清理。</summary>
    /// <returns>验证断开原请求不会撤销已受理的批次或允许凭证重放。</returns>
    [Fact]
    public async Task ReloadDuringCleanupKeepsTheAcceptedRun()
    {
        await using var app = await Start(false);
        var store = app.Services.GetRequiredService<ISchedulerStore>();
        await store.CommitAsync(new(Entries: Enumerable.Range(0, 3001).Select(_ =>
            new ManagementEntry(Guid.NewGuid(), DateTimeOffset.UtcNow.AddDays(-10), "sample", "测试审计", null, true)).ToArray()), default);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var session = await client.GetAsync("/ops/scheduler/session");
        var csrf = await session.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Add(csrf.GetProperty("headerName").GetString()!, csrf.GetProperty("token").GetString()!);
        client.DefaultRequestHeaders.Add("Cookie", session.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        const string url = "/ops/scheduler/api/maintenance";
        using var estimate = await client.PostAsJsonAsync(url + "/preview", new MaintenanceRequest(HistoryCategory.Audit, 1));
        var ticket = (await estimate.Content.ReadFromJsonAsync<MaintenancePreview>())!;
        var path = url + "/clean/" + ticket.Id;
        using var request = new CancellationTokenSource();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var post = client.PostAsync(path, null, request.Token);
        MaintenanceStatus state;
        do
        {
            await Task.Delay(20, limit.Token);
            state = (await client.GetFromJsonAsync<MaintenanceStatus>(url, limit.Token))!;
        } while (state.Progress is not { Processed: > 0 } && state.Runs.Count == 0);
        Assert.True(state.Running);
        request.Cancel();
        try { (await post).Dispose(); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        do
        {
            await Task.Delay(25, limit.Token);
            state = (await client.GetFromJsonAsync<MaintenanceStatus>(url, limit.Token))!;
        } while (state.Running);
        var run = Assert.Single(state.Runs);
        Assert.True(run.Success);
        Assert.Equal(3001, Assert.Single(run.Items).Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(path, null)).StatusCode);
    }

    [Fact]
    public async Task CronPreviewRequiresAuthorizationAndSupportsReadOnlyDashboard()
    {
        await using var app = await Start(true);
        using var client = app.GetTestClient();
        const string path = "/ops/scheduler/api/triggers/cron-preview?timeZoneId=Asia%2FShanghai&cron=";
        var url = path + Uri.EscapeDataString("5 * * 1-2 */2 1,2,3,4,5");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        var times = await client.GetFromJsonAsync<DateTimeOffset[]>(url);
        Assert.NotNull(times);
        Assert.Equal(5, times.Length);
        Assert.All(times, time =>
        {
            Assert.Equal(TimeSpan.FromHours(8), time.Offset);
            Assert.Equal(5, time.Second);
            Assert.Equal(1, time.Month % 2);
            Assert.InRange(time.Day, 1, 2);
            Assert.InRange(time.DayOfWeek, DayOfWeek.Monday, DayOfWeek.Friday);
        });
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path + "invalid")).StatusCode);
    }

    [Fact]
    public async Task DashboardReadOnlyRejectsMutation()
    {
        await using var app = await Start(true);
        using var client = app.GetTestClient(); client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ops/scheduler/api/snapshot")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/ops/scheduler/api/jobs/samples")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/ops/scheduler/api/jobs/samples",
            new { sampleKeys = new[] { "joborbit.example.sales" } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ops/scheduler/api/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ops/scheduler/api/maintenance")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ops/scheduler/api/maintenance/tables")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/ops/scheduler/api/maintenance/policy", new MaintenanceCommand(0, Reset: true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/ops/scheduler/api/settings", new SettingsCommand(0, Reset: true))).StatusCode);
        await app.Services.GetRequiredService<SchedulerEngine>().RegisterAsync(new("readonly", "noop", PayloadJson: "{\"password\":\"test\"}"));
        var row = Assert.Single((await client.GetFromJsonAsync<JobRecord[]>("/ops/scheduler/api/jobs"))!);
        var page = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/ops/scheduler/api/jobs/directory");
        Assert.Equal(row.Id, page.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.DoesNotContain("password", page.ToString());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ops/scheduler/api/triggers/directory")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/ops/scheduler/api/scheduler-health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/ops/scheduler/api/outbox")).StatusCode);
        Assert.Null(row.Definition.PayloadJson);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/ops/scheduler/api/jobs/" + row.Id + "/configuration")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/ops/scheduler/api/jobs", new { definition = new { key = "test", handlerKey = "noop" } })).StatusCode);
    }
    [Fact]
    public async Task ScopedAccessRejectsCrossGroupReadsAndWrites()
    {
        await using var app = await Start(false);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var a = await engine.RegisterAsync(new("east", "noop", Group: "east", PayloadJson: "{\"key\":1}"));
        var b = await engine.RegisterAsync(new("west", "noop", Group: "west"));
        var hidden = await engine.TriggerNowAsync(b.Id);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        client.DefaultRequestHeaders.Add("X-Test-Group", "east");
        var session = await client.GetAsync("/ops/scheduler/session");
        var token = await session.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("token").GetString()!);
        client.DefaultRequestHeaders.Add("Cookie", session.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        const string root = "/ops/scheduler/api/";
        var visible = Assert.Single((await client.GetFromJsonAsync<JobRecord[]>(root + "jobs"))!);
        Assert.Equal(a.Id, visible.Id);
        Assert.Null(visible.Definition.PayloadJson);
        Assert.Equal(0, (await client.GetFromJsonAsync<ExecutionPage>(root + "executions/page?pageSize=15&page=1"))!.Total);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "executions/" + hidden)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "jobs/batch-run", new BatchRun(Guid.NewGuid(), [b.Id]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync(root + "jobs/" + a.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "audit")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "audit?operations=true")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "outbox")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "outbox/receipts?jobKey=noop")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "work-log")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "nodes")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "host-resources")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "worker-capacity")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "maintenance")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "maintenance/tables")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "maintenance/preview", new MaintenanceRequest(HistoryCategory.Alerts, 1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "settings", new SettingsCommand(0, Reset: true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "groups", new GroupCommand("create", 0, "east"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(root + "backfills")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(root + "jobs/batch-run", new BatchRun(Guid.NewGuid(), [a.Id]))).StatusCode);
        // 延迟执行沿用执行权限，分组边界与普通手动执行一致。
        var reservation = new { delaySeconds = 300, requestId = Guid.NewGuid(), payloadJson = "2" };
        // 独立 HTTP 请求没有任务分组可授权，不能由通用 run-after 路由放行。
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "http/run-after", reservation)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "jobs/" + b.Id + "/run-after", reservation)).StatusCode);
        var delayedUrl = root + "jobs/" + a.Id + "/run-after";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(delayedUrl, new { delaySeconds = 0 })).StatusCode);
        var reserved = await client.PostAsJsonAsync(delayedUrl, reservation);
        reserved.EnsureSuccessStatusCode();
        var executionId = (await reserved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("executionId").GetGuid();
        Assert.Equal(ExecutionStatus.Delayed, (await engine.GetExecutionAsync(executionId))!.Status);
        var plan = Assert.Single((await client.GetFromJsonAsync<DelayedPlanPage>(root + "delayed-plans"))!.Items,
            p => p.Id == executionId);
        Assert.Equal(reservation.requestId, plan.RequestId);
        Assert.Equal("manual", plan.Source);
        Assert.Equal(TimeSpan.FromMinutes(5), plan.ScheduledAtUtc - plan.CreatedAtUtc);
        Assert.Equal(1, (await client.GetFromJsonAsync<SchedulerSnapshot>(root + "snapshot"))!.Delayed);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "jobs/" + a.Id + "/run-plan", new RunPlan(Guid.NewGuid(), ReplayId: hidden))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "jobs/" + a.Id + "/run-plan", new RunPlan(Guid.NewGuid(), FromDate: new(2025, 1, 1), ToDate: new(2025, 1, 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(root + "jobs/" + a.Id + "/configuration")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "jobs/export", new { ids = new[] { a.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(root + "executions/export", null)).StatusCode);
        var revisions = await client.GetFromJsonAsync<JobRevision[]>(root + "jobs/" + a.Id + "/versions");
        Assert.Null(Assert.Single(revisions!).Definition.PayloadJson);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(root + "jobs/" + a.Id + "/restore",
            new { entryId = revisions![0].Id, expectedVersion = 1 })).StatusCode);
        client.DefaultRequestHeaders.Remove("X-Test-Group");
        var masked = await client.GetFromJsonAsync<JobRecord[]>(root + "jobs");
        Assert.Contains("***", masked!.Single(j => j.Id == a.Id).Definition.PayloadJson);
        var config = await client.GetFromJsonAsync<JobRecord>(root + "jobs/" + a.Id + "/configuration");
        Assert.Equal(a.Definition.PayloadJson, config!.Definition.PayloadJson);
        Assert.NotEmpty((await client.GetFromJsonAsync<JsonElement[]>(root + "audit"))!);
        Assert.Empty((await client.GetFromJsonAsync<JsonElement[]>(root + "audit?operations=true"))!);
        await engine.PruneHistoryAsync(7, false, category: HistoryCategory.OperationLogs);
        var operations = (await client.GetFromJsonAsync<JsonElement[]>(root + "audit?operations=true"))!;
        Assert.Equal(2, operations.Length);
        Assert.Equal("完成", operations[0].GetProperty("operation").GetProperty("stage").GetString());
        Assert.Equal("operation_logs", operations[0].GetProperty("operation").GetProperty("tables")[0].GetProperty("source").GetString());
        var edited = await engine.UpdateJobCheckedAsync(a.Id, a.Definition with { Name = "new" }, a.Version);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.UpdateJobCheckedAsync(a.Id, a.Definition, a.Version));
        var rule = await engine.AddTriggerAsync(a.Id, TriggerDefinition.Rate(60));
        await engine.UpdateTriggerCheckedAsync(rule.Id, TriggerDefinition.Rate(120), rule.Generation);
        var ruleVersions = await engine.TriggerRevisionsAsync(rule.Id, default);
        Assert.Equal(new long[] { 120, 60 }, ruleVersions.Select(r => r.Definition.IntervalSeconds));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.UpdateTriggerCheckedAsync(rule.Id, TriggerDefinition.Rate(90), rule.Generation));
        var versions = await engine.RevisionsAsync(a.Id, default);
        Assert.Equal(2, versions.Length);
        Assert.All(versions, r => Assert.Null(r.Definition.PayloadJson));
        Assert.Equal(3, await engine.RestoreAsync(a.Id, versions[^1].Id, edited.Version, default));
        var previous = await client.GetFromJsonAsync<JobRevision[]>(root + "jobs/" + a.Id + "/versions?beforeVersion=2");
        Assert.Equal(new long?[] { 3, 1 }, previous!.Select(x => x.Version));
        var summaries = await (await client.PostAsync(root + "executions/export?jobId=" + a.Id, null))
            .Content.ReadFromJsonAsync<ExecutionSummary[]>();
        Assert.Equal(2, summaries!.Length);
        Assert.All(summaries, item => Assert.Equal(a.Id, item.JobId));
        Assert.Equal("Delayed", Assert.Single(summaries, item => item.ExecutionId == executionId).Status);
    }

    /// <summary>使用宿主认证时目录与补选都必须服从分组权限和防伪校验。</summary>
    /// <returns>检查越权批次不会写入部分任务，且原目录中的地址和参数不下发。</returns>
    [Fact]
    public async Task SampleCatalogHonorsHostPermissions()
    {
        await using var app = await Start(false, configure: services =>
        {
            services.AddSingleton<ISchedulerAccessProvider, SampleEditor>();
            services.AddSingleton(new InitializationSample(new("east.example", "noop", "示例", "east", """{"value":"private"}"""), "东区演示"));
        });
        const string path = "/ops/scheduler/api/jobs/samples";
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        var catalog = await client.GetFromJsonAsync<JsonElement[]>(path);
        var item = Assert.Single(catalog!);
        Assert.Equal("east.example", item.GetProperty("key").GetString());
        Assert.DoesNotContain("private", item.GetRawText());
        var batch = new { sampleKeys = new[] { "east.example" } };
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, batch)).StatusCode);
        using var session = await client.GetAsync("/ops/scheduler/session");
        var csrf = await session.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Add(csrf.GetProperty("headerName").GetString()!, csrf.GetProperty("token").GetString()!);
        client.DefaultRequestHeaders.Add("Cookie", session.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        using var crossGroup = await client.PostAsJsonAsync(path, new { sampleKeys = new[] { "east.example", "joborbit.example.sales" } });
        Assert.Equal(HttpStatusCode.Forbidden, crossGroup.StatusCode);
        var scheduler = app.Services.GetRequiredService<IScheduler>();
        Assert.Empty(await scheduler.ListJobsAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(path, batch)).StatusCode);
        Assert.Equal("east.example", Assert.Single(await scheduler.ListJobsAsync()).Definition.Key);
    }

    /// <summary>由管理 API 权限过滤器读取，模拟只能编辑东区任务的宿主账号。</summary>
    private sealed class SampleEditor : ISchedulerAccessProvider
    {
        /// <summary>将测试请求限定在指定分组。</summary>
        /// <param name="context">宿主已认证的请求。</param><returns>仅含查看和编辑权限的账号。</returns>
        public ValueTask<SchedulerAccess?> GetAsync(HttpContext context) =>
            ValueTask.FromResult<SchedulerAccess?>(new("editor", ["east"], ["view", "edit"]));
    }

    [Fact]
    public async Task DashboardCanBeDisabled()
    {
        await using var app = await Start(false, false);
        using var client = app.GetTestClient(); client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/ops/scheduler/")).StatusCode);
    }
    [Fact, Trait("Category", "MySql")]
    public async Task SchemaAutoAndValidateAreRepeatable()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL");
        if (string.IsNullOrWhiteSpace(connection)) return;
        await MySqlSchemaManager.MigrateAsync(connection);
        await MySqlSchemaManager.MigrateAsync(connection);
        await MySqlSchemaManager.MigrateAsync(connection, new MySqlSchemaOptions { Mode = SchemaMode.Validate });
        await using var c = new MySqlConnection(connection); await c.OpenAsync();
        using var cmd = new MySqlCommand("SELECT MAX(version) FROM es_schema_history", c);
        Assert.Equal(MySqlSchemaManager.CurrentVersion, Convert.ToInt32(await cmd.ExecuteScalarAsync()));
    }
    /// <summary>模拟业务库回执，只允许核对一次，验证管理端不会自动重投或泄露业务输入。</summary>
    private sealed class ReviewSource : IOutboxDirectory
    {
        private readonly Guid _request = Guid.NewGuid();
        private bool _waiting = true;
        /// <inheritdoc/>
        public string JobKey => "billing";
        /// <inheritdoc/>
        public Task<IReadOnlyList<DeliveryReceipt>> FindAsync(string? businessKey, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DeliveryReceipt>>(_waiting
                ? [new(_request, new("order", "SO1"), DateTimeOffset.UtcNow, null, "Review", 8, "reserved", null)] : []);
        /// <inheritdoc/>
        public Task<bool> RetryAsync(Guid id, CancellationToken ct = default)
        {
            if (!_waiting || id != _request) return Task.FromResult(false);
            _waiting = false;
            return Task.FromResult(true);
        }
    }

    /// <summary>发件箱必须显式暴露，收到确认后只处理一次原投递。</summary>
    /// <returns>验证会话、目标匹配和状态冲突。</returns>
    [Fact]
    public async Task ExposesOnlyOptedInOutboxAndProtectsRetry()
    {
        await using var app = await Start(false, configure: services => services.AddSingleton<IOutboxDirectory>(new ReviewSource()));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var session = await client.GetAsync("/ops/scheduler/session");
        var token = await session.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(token.GetProperty("supportsOutbox").GetBoolean());
        client.DefaultRequestHeaders.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("token").GetString()!);
        client.DefaultRequestHeaders.Add("Cookie", session.Headers.GetValues("Set-Cookie").First().Split(';')[0]);
        const string root = "/ops/scheduler/api/outbox";
        Assert.Equal("billing", Assert.Single((await client.GetFromJsonAsync<string[]>(root))!));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(root + "/receipts?jobKey=unknown")).StatusCode);
        var row = Assert.Single((await client.GetFromJsonAsync<DeliveryReceipt[]>(root + "/receipts?jobKey=billing"))!);
        var url = $"{root}/{row.RequestId}/retry?jobKey=billing";
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(url, null)).StatusCode);
    }

    private static async Task<WebApplication> Start(bool readOnly, bool enabled = true, Action<IServiceCollection>? configure = null)
    {
        var b = WebApplication.CreateBuilder(); b.WebHost.UseTestServer();
        b.Services.AddJobOrbit().AddJob<Noop>("noop");
        b.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, TestAuth>("Test", _ => { });
        b.Services.AddAuthorization(o => o.AddPolicy("SchedulerAdmin", p => p.RequireAuthenticatedUser()));
        b.Services.AddJobOrbitDashboard(configure: o => { o.Path = "/ops/scheduler"; o.ReadOnly = readOnly; o.Enabled = enabled; });
        configure?.Invoke(b.Services);
        var app = b.Build(); app.UseAuthentication(); app.UseAuthorization(); app.MapJobOrbitDashboard(); await app.StartAsync(); return app;
    }
    public sealed class Noop : IScheduledJob { public ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken ct) => ValueTask.CompletedTask; }
    public sealed class TestAuth(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(Request.Headers["X-Test-Admin"] == "yes"
            ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(Request.Headers.ContainsKey("X-Test-Group") ?
            [new Claim(ClaimTypes.NameIdentifier, "test-admin"), new Claim("scheduler.group", Request.Headers["X-Test-Group"].ToString()), new Claim("scheduler.permission", "view"), new Claim("scheduler.permission", "execute")] :
            [new Claim(ClaimTypes.NameIdentifier, "test-admin")], Scheme.Name)), Scheme.Name))
            : AuthenticateResult.NoResult());
    }
}
