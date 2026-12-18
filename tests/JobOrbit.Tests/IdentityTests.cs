using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>在没有宿主认证方案的 WebApplication 内验证首次安装、会话隔离、密码持久化和事件推送。</summary>
public sealed class IdentityTests
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "joborbit-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _password = Guid.NewGuid().ToString("N");

    private async Task<WebApplication> Start(string? mysql = null, bool restart = false, bool auto = false,
        string? path = "/ops", TimeProvider? clock = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["JobOrbit:Scan:Enabled"] = "false";
        builder.Configuration["JobOrbit:Authentication:DataDirectory"] = _directory;
        if (path != null) builder.Configuration["JobOrbit:Dashboard:Path"] = path;
        if (auto) builder.Configuration["JobOrbit:Authentication:AutoInitialize"] = "true";
        if (restart) builder.Configuration["JobOrbit:Dashboard:SetupTheme"] = "light";
        if (!restart)
        {
            builder.Configuration["JobOrbit:Authentication:Username"] = "operator";
            builder.Configuration["JobOrbit:Authentication:Password"] = _password;
        }
        if (mysql != null) builder.Configuration["ConnectionStrings:JobOrbit"] = mysql;
        var scheduler = builder.AddJobOrbit();
        if (clock != null) scheduler.UseClock(clock);
        var app = builder.Build();
        app.MapJobOrbit();
        await app.StartAsync();
        return app;
    }

    /// <summary>TestServer 默认没有 Cookie 容器，用独立浏览器状态模拟登录前后令牌轮换。</summary>
    private sealed class Browser(HttpClient client, string path = "/ops")
    {
        private readonly Dictionary<string, string> _cookies = [];
        internal readonly HttpClient Client = client;
        internal string[] Options { get; private set; } = [];
        internal string? CookieScope { get; private set; }

        /// <summary>收集服务器的 Cookie 替换和清除指令。</summary>
        /// <param name="response">当前请求响应。</param>
        private void Accept(HttpResponseMessage response)
        {
            if (!response.Headers.TryGetValues("Set-Cookie", out var cookies)) return;
            foreach (var value in cookies)
            {
                if (value.StartsWith("JobOrbit.", StringComparison.Ordinal))
                    CookieScope = value.Split(';').Select(x => x.Trim()).First(x => x.StartsWith("path=", StringComparison.OrdinalIgnoreCase))[5..];
                var pair = value.Split(';')[0].Split('=', 2);
                _cookies[pair[0]] = pair[1];
            }
            Client.DefaultRequestHeaders.Remove("Cookie");
            Client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", _cookies.Select(p => p.Key + "=" + p.Value)));
        }

        /// <summary>读取首装状态并替换防伪令牌。</summary>
        /// <returns>当前账号对应的登录或初始化阶段。</returns>
        internal async Task<string> State()
        {
            using var response = await Client.GetAsync(path + "/auth/state");
            Accept(response);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Options = body.GetProperty("samples") is { ValueKind: JsonValueKind.Array } samples
                ? samples.EnumerateArray().Select(x => x.GetProperty("key").GetString()!).ToArray() : [];
            var header = body.GetProperty("headerName").GetString()!;
            Client.DefaultRequestHeaders.Remove(header);
            Client.DefaultRequestHeaders.Add(header, body.GetProperty("token").GetString()!);
            return body.GetProperty("state").GetString()!;
        }

        /// <summary>向内置认证端点提交命令并接收新的 Cookie。</summary>
        /// <param name="action">操作名称。</param><param name="password">口令。</param>
        /// <param name="next">改密时使用的新密码。</param><returns>响应状态码。</returns>
        internal async Task<HttpStatusCode> Post(string action, string password = "", string? next = null)
        {
            using var response = await Client.PostAsJsonAsync(path + "/auth/" + action, new { username = "operator", password, newPassword = next });
            Accept(response);
            return response.StatusCode;
        }

        /// <summary>模拟首装勾选，保留登录后的防伪头。</summary>
        /// <param name="sampleKeys">浏览器提交的任务标识。</param><returns>初始化请求的响应状态。</returns>
        internal async Task<HttpStatusCode> Initialize(params string[] sampleKeys)
        {
            using var response = await Client.PostAsJsonAsync(path + "/auth/initialize", new { sampleKeys });
            return response.StatusCode;
        }
    }

    /// <summary>验证默认路径和多级自定义路径上的登录、尾斜杠、Cookie 及管理接口一致。</summary>
    /// <param name="path">配置中的路径，空引用表示使用组件默认值。</param>
    /// <param name="mount">预期的路由前缀。</param>
    /// <returns>从浏览器访问到初始化完成的检查结果。</returns>
    [Theory]
    [InlineData(null, "/job-orbit")]
    [InlineData("/company/ops.jobs/", "/company/ops.jobs")]
    public async Task DashboardUsesConfiguredMount(string? path, string mount)
    {
        try
        {
            await using var app = await Start(path: path);
            var client = app.GetTestClient();
            var user = new Browser(client, mount);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/scheduler/")).StatusCode);
            Assert.Equal(mount + "/", (await client.GetAsync(mount)).Headers.Location?.OriginalString);
            Assert.Contains("joborbit-auth", await client.GetStringAsync(mount + "/"));
            Assert.Equal("login", await user.State());
            Assert.Equal(HttpStatusCode.NoContent, await user.Post("login", _password));
            Assert.Equal(mount, user.CookieScope);
            Assert.Equal("pending", await user.State());
            Assert.Equal(HttpStatusCode.NoContent, await user.Initialize());
            await app.Services.GetRequiredService<IScheduler>().GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(mount + "/session")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(mount + "/api/jobs")).StatusCode);
            await app.StopAsync();
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>请求头已收到后才触发初始化，验证同一连接最终收到真实的 ready 状态。</summary>
    /// <returns>检查改密、登出、重启以及首装前禁止管理操作的断言。</returns>
    [Fact]
    public async Task InternalLoginBootstrapsOnceAndRevokesOldCredentials()
    {
        var next = Guid.NewGuid().ToString("N");
        try
        {
            await using (var app = await Start())
            {
                var browser = new Browser(app.GetTestClient());
                var shell = await browser.Client.GetStringAsync("/ops/");
                Assert.Contains("joborbit-auth", shell);
                Assert.Contains("joborbit-setup-theme\" content=\"Dark\"", shell);
                Assert.Equal(HttpStatusCode.Unauthorized, (await browser.Client.GetAsync("/ops/api/jobs")).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await browser.Client.GetAsync("/ops/api/work-log")).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await browser.Client.GetAsync("/ops/auth/progress")).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, await browser.Post("login", _password));
                Assert.Equal("login", await browser.State());
                Assert.Equal(HttpStatusCode.Unauthorized, await browser.Post("login", "incorrect"));
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("login", _password));
                Assert.Equal("pending", await browser.State());
                var scheduler = app.Services.GetRequiredService<IScheduler>();
                await Assert.ThrowsAsync<SchedulerValidationException>(() => scheduler.GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(2)));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await browser.Client.GetAsync("/ops/api/jobs")).StatusCode);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var response = await browser.Client.GetAsync("/ops/auth/progress", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
                Assert.Equal("event: progress", await reader.ReadLineAsync(timeout.Token));
                Assert.Contains("pending", await reader.ReadLineAsync(timeout.Token));
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("initialize"));
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("initialize"));
                var tail = await reader.ReadToEndAsync(timeout.Token);
                Assert.DoesNotContain("pending", tail);
                Assert.Contains("ready", tail);
                Assert.Contains("100", tail);
                Assert.Equal("ready", await browser.State());
                Assert.Empty(await scheduler.ListJobsAsync());
                Assert.DoesNotContain("joborbit.example", (await browser.Client.GetFromJsonAsync<string[]>("/ops/api/handlers"))!);
                Assert.Equal(HttpStatusCode.OK, (await browser.Client.GetAsync("/ops/api/jobs")).StatusCode);
                var log = Assert.Single((await browser.Client.GetFromJsonAsync<StartupLogRun[]>("/ops/api/work-log"))!);
                Assert.Equal("ready", log.State);
                Assert.Contains(log.Entries, e => e.Message.Contains("自动扫描已关闭"));
                Assert.DoesNotContain(_password, JsonSerializer.Serialize(log));
                var second = new Browser(app.GetTestClient());
                await second.State();
                Assert.Equal(HttpStatusCode.NoContent, await second.Post("login", _password));
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("password", _password, next));
                Assert.Equal("login", await second.State());
                Assert.Equal("ready", await browser.State());
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("logout"));
                Assert.Equal("login", await browser.State());
                var content = await File.ReadAllTextAsync(Path.Combine(_directory, "administrator.json"));
                Assert.DoesNotContain(_password, content);
                Assert.DoesNotContain(next, content);
                await app.StopAsync();
            }
            await using var restarted = await Start(restart: true);
            var user = new Browser(restarted.GetTestClient());
            Assert.Contains("joborbit-setup-theme\" content=\"Light\"", await user.Client.GetStringAsync("/ops/"));
            await user.State();
            Assert.Equal(HttpStatusCode.Unauthorized, await user.Post("login", _password));
            Assert.Equal(HttpStatusCode.NoContent, await user.Post("login", next));
            await restarted.Services.GetRequiredService<IScheduler>().GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("ready", await user.State());
            var history = await user.Client.GetFromJsonAsync<StartupLogRun[]>("/ops/api/work-log");
            Assert.Equal(2, history!.Length);
            Assert.NotEqual(history[0].Id, history[1].Id);
            Assert.All(history, run => Assert.Equal("ready", run.State));
            await restarted.StopAsync();
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>首装请求不能注入任意任务，选中的任务能实际执行，重启内存节点只还原管理员选项。</summary>
    /// <returns>验证目录可见性、重复提交、倒计时和恢复。</returns>
    [Fact]
    public async Task OnlySelectedExamplesRunAndRestore()
    {
        const string sales = "joborbit.example.sales", reminder = "joborbit.example.reminder", stock = "joborbit.example.inventory";
        string[] keys = [sales, reminder, stock];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        try
        {
            await using (var app = await Start())
            {
                var user = new Browser(app.GetTestClient());
                Assert.Equal("login", await user.State());
                Assert.Empty(user.Options);
                Assert.Equal(HttpStatusCode.Unauthorized, await user.Initialize(sales));
                Assert.Equal(HttpStatusCode.NoContent, await user.Post("login", _password));
                Assert.Equal("pending", await user.State());
                Assert.All(keys, k => Assert.Contains(k, user.Options));
                Assert.Equal(HttpStatusCode.BadRequest, await user.Initialize(sales, "arbitrary.job"));
                Assert.Equal(HttpStatusCode.BadRequest, await user.Initialize(sales, sales));
                Assert.Equal("pending", await user.State());
                Assert.Equal(HttpStatusCode.NoContent, await user.Initialize(keys));
                Assert.Equal(HttpStatusCode.NoContent, await user.Initialize(stock, sales, reminder));
                Assert.Equal(HttpStatusCode.Conflict, await user.Initialize(stock));
                var scheduler = app.Services.GetRequiredService<IScheduler>();
                var jobs = await scheduler.ListJobsAsync(ct);
                Assert.Equal(keys.Order(), jobs.Select(j => j.Definition.Key).Order());
                foreach (var job in jobs)
                {
                    var trigger = Assert.Single(await scheduler.ListTriggersAsync(job.Id, ct));
                    Assert.Equal(TriggerStatus.Active, trigger.Status);
                    Assert.True(trigger.NextAtUtc > job.CreatedAtUtc);
                }
                var rule = Assert.Single(await scheduler.ListTriggersAsync(jobs.Single(j => j.Definition.Key == stock).Id, ct));
                Assert.Equal(3, rule.Definition.MaxFires);
                Assert.Equal("ready", await user.State());
                Assert.Empty(user.Options);
                foreach (var key in new[] { sales, reminder })
                {
                    var id = await scheduler.TriggerNowAsync(jobs.Single(j => j.Definition.Key == key).Id, ct: ct);
                    ExecutionRecord? execution;
                    while ((execution = await scheduler.GetExecutionAsync(id, ct)) is not { IsTerminal: true })
                        await Task.Delay(20, ct);
                    Assert.Equal(ExecutionStatus.Succeeded, execution.Status);
                    Assert.Contains(key == sales ? "504.2" : "倒计时", execution.Attempts.Last().Report!.Result);
                }
                Assert.Equal(1, (await scheduler.GetSnapshotAsync(ct)).Delayed);
                await app.StopAsync(ct);
            }
            await using var next = await Start(restart: true);
            var engine = next.Services.GetRequiredService<IScheduler>();
            var restored = await engine.ListJobsAsync(ct);
            Assert.Equal(keys.Order(), restored.Select(j => j.Definition.Key).Order());
            foreach (var job in restored) Assert.Single(await engine.ListTriggersAsync(job.Id, ct));
            await next.StopAsync(ct);
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>同一目录在安装后仍可补选，并发提交、暂停或回收都不能产生第二份配置。</summary>
    /// <returns>校验鉴权、批次原子性、触发器和内存模式重启选择。</returns>
    [Fact]
    public async Task AddSamplesAfterSetupSkipsOccupiedKeysAndRestoresSelections()
    {
        const string path = "/ops/api/jobs/samples";
        const string sales = "joborbit.example.sales", stock = "joborbit.example.inventory", reminder = "joborbit.example.reminder";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        try
        {
            await using (var app = await Start())
            {
                var user = new Browser(app.GetTestClient());
                Assert.Equal(HttpStatusCode.Unauthorized, (await user.Client.GetAsync(path, ct)).StatusCode);
                await user.State();
                Assert.Equal(HttpStatusCode.NoContent, await user.Post("login", _password));
                await user.State();
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await user.Client.GetAsync(path, ct)).StatusCode);
                Assert.Equal(HttpStatusCode.NoContent, await user.Initialize(sales));
                var scheduler = app.Services.GetRequiredService<IScheduler>();
                var original = Assert.Single(await scheduler.ListJobsAsync(ct));
                var paused = await scheduler.SetJobStatusAsync(original.Id, JobStatus.Paused, ct);
                var catalog = await user.Client.GetFromJsonAsync<JsonElement[]>(path, ct);
                Assert.Equal("Paused", Assert.Single(catalog!, x => x.GetProperty("key").GetString() == sales).GetProperty("status").GetString());
                Assert.All(catalog!, x => Assert.False(x.TryGetProperty("payloadJson", out _)));
                using var invalid = await user.Client.PostAsJsonAsync(path, new { sampleKeys = new[] { stock, "unregistered" } }, ct);
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                Assert.Single(await scheduler.ListJobsAsync(ct));
                var batch = new { sampleKeys = new[] { sales, stock, stock } };
                var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
                {
                    using var response = await user.Client.PostAsJsonAsync(path, batch, ct);
                    response.EnsureSuccessStatusCode();
                    return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                }));
                Assert.Equal(1, results.Sum(x => x.GetProperty("added").GetInt32()));
                Assert.Equal(3, results.Sum(x => x.GetProperty("skipped").GetInt32()));
                var jobs = await scheduler.ListJobsAsync(ct);
                Assert.Equal(2, jobs.Count);
                Assert.Equal(paused, jobs.Single(j => j.Id == original.Id));
                var inventory = jobs.Single(j => j.Definition.Key == stock);
                Assert.Single(await scheduler.ListTriggersAsync(inventory.Id, ct));
                var deleted = await scheduler.SetJobStatusAsync(inventory.Id, JobStatus.Deleted, ct);
                using var supplement = await user.Client.PostAsJsonAsync(path, new { sampleKeys = new[] { stock, reminder } }, ct);
                supplement.EnsureSuccessStatusCode();
                var result = await supplement.Content.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal(1, result.GetProperty("added").GetInt32());
                Assert.Equal(1, result.GetProperty("skipped").GetInt32());
                Assert.Equal(deleted, (await scheduler.ListJobsAsync(ct)).Single(j => j.Id == inventory.Id));
                Assert.Single(await scheduler.ListTriggersAsync(inventory.Id, ct));
                await app.StopAsync(ct);
            }
            await using var restarted = await Start(restart: true);
            var restored = await restarted.Services.GetRequiredService<IScheduler>().ListJobsAsync(ct);
            Assert.Equal(new[] { stock, reminder, sales }.Order(), restored.Select(j => j.Definition.Key).Order());
            await restarted.StopAsync(ct);
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>管理员可能在宿主运行很久后才补选。使用虚拟时间验证计划以提交时刻起算，并由调度器自动派发。</summary>
    /// <returns>目录内每项有一条有效规则，提醒只预约一次，汇总按频率执行。</returns>
    [Fact]
    public async Task AddedExamplesRunFromTheirOwnTriggers()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        try
        {
            await using var app = await Start(clock: clock);
            var user = new Browser(app.GetTestClient());
            await user.State();
            Assert.Equal(HttpStatusCode.NoContent, await user.Post("login", _password));
            await user.State();
            var keys = user.Options;
            Assert.Equal(HttpStatusCode.NoContent, await user.Initialize());
            var scheduler = app.Services.GetRequiredService<IScheduler>();
            Assert.Empty(await scheduler.ListJobsAsync(ct));
            clock.Advance(TimeSpan.FromMinutes(5));
            using var response = await user.Client.PostAsJsonAsync("/ops/api/jobs/samples", new { sampleKeys = keys }, ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            Assert.Equal(keys.Length, result.GetProperty("triggers").GetInt32());
            var jobs = (await scheduler.ListJobsAsync(ct)).ToDictionary(x => x.Definition.Key);
            Assert.Equal(keys.Length, jobs.Count);
            foreach (var job in jobs.Values)
            {
                var rule = Assert.Single(await scheduler.ListTriggersAsync(job.Id, ct));
                Assert.True(rule.NextAtUtc > clock.GetUtcNow());
                Assert.Equal(TriggerStatus.Active, rule.Status);
            }
            var reminder = jobs["joborbit.example.reminder"];
            var sales = jobs["joborbit.example.sales"];
            var first = Assert.Single(await scheduler.ListTriggersAsync(reminder.Id, ct));
            Assert.Equal(clock.GetUtcNow().AddSeconds(10), first.NextAtUtc);
            clock.Advance(TimeSpan.FromSeconds(10));
            while (!(await scheduler.GetHistoryAsync(reminder.Id, ct: ct)).Any(x => x.Status == ExecutionStatus.Succeeded))
                await Task.Delay(10, ct);
            Assert.Null(Assert.Single(await scheduler.ListTriggersAsync(reminder.Id, ct)).NextAtUtc);
            Assert.Equal(1, (await scheduler.GetSnapshotAsync(ct)).Delayed);
            clock.Advance(TimeSpan.FromSeconds(20));
            while (!(await scheduler.GetHistoryAsync(sales.Id, ct: ct)).Any(x => x.Status == ExecutionStatus.Succeeded))
                await Task.Delay(10, ct);
            var summary = Assert.Single(await scheduler.GetHistoryAsync(sales.Id, ct: ct));
            Assert.Equal(Assert.Single(await scheduler.ListTriggersAsync(sales.Id, ct)).Id, summary.TriggerId);
            clock.Advance(TimeSpan.FromSeconds(10));
            while ((await scheduler.GetHistoryAsync(reminder.Id, ct: ct)).Count(x => x.Status == ExecutionStatus.Succeeded) < 2)
                await Task.Delay(10, ct);
            Assert.Equal(0, (await scheduler.GetSnapshotAsync(ct)).Delayed);
            await app.StopAsync(ct);
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>模拟旧版仅有任务的安装。只有显式补建且定义仍匹配时才能附加规则，不能恢复管理员删除的规则。</summary>
    /// <returns>并发补建、原记录保护、重放和删除保护的断言。</returns>
    [Fact]
    public async Task AttachMissingSampleTriggerRequiresMatchingJobAndExplicitSelection()
    {
        const string path = "/ops/api/jobs/samples", key = "joborbit.example.sales";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        try
        {
            await using var app = await Start();
            var user = new Browser(app.GetTestClient());
            await user.State();
            Assert.Equal(HttpStatusCode.NoContent, await user.Post("login", _password));
            await user.State();
            Assert.Equal(HttpStatusCode.NoContent, await user.Initialize());
            var scheduler = app.Services.GetRequiredService<IScheduler>();
            var job = await scheduler.RegisterAsync(new(key, "joborbit.example", "订单金额汇总", "内置示例"), ct: ct);
            var catalog = await user.Client.GetFromJsonAsync<JsonElement[]>(path, ct);
            Assert.Equal(job.Id, Assert.Single(catalog!, x => x.GetProperty("key").GetString() == key).GetProperty("triggerTarget").GetGuid());
            using var normal = await user.Client.PostAsJsonAsync(path, new { sampleKeys = new[] { key } }, ct);
            normal.EnsureSuccessStatusCode();
            Assert.Empty(await scheduler.ListTriggersAsync(job.Id, ct));

            async Task<int> Repair(Guid id)
            {
                var request = new { sampleKeys = new[] { key }, triggerTargets = new Dictionary<string, Guid> { [key] = id } };
                using var response = await user.Client.PostAsJsonAsync(path, request, ct);
                response.EnsureSuccessStatusCode();
                var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal(0, result.GetProperty("added").GetInt32());
                return result.GetProperty("repaired").GetInt32();
            }
            Assert.Equal(0, await Repair(Guid.NewGuid()));
            await scheduler.SetJobStatusAsync(job.Id, JobStatus.Paused, ct);
            Assert.Equal(0, await Repair(job.Id));
            await scheduler.SetJobStatusAsync(job.Id, JobStatus.Active, ct);
            await scheduler.UpdateJobAsync(job.Id, job.Definition with { Name = "自定义任务" }, ct);
            Assert.Equal(0, await Repair(job.Id));
            var original = await scheduler.UpdateJobAsync(job.Id, job.Definition, ct);
            Assert.Equal(1, (await Task.WhenAll(Repair(job.Id), Repair(job.Id))).Sum());
            Assert.Equal(original, Assert.Single(await scheduler.ListJobsAsync(ct)));
            var trigger = Assert.Single(await scheduler.ListTriggersAsync(job.Id, ct));
            await scheduler.SetTriggerStatusAsync(trigger.Id, TriggerStatus.Paused, ct);
            Assert.Equal(0, await Repair(job.Id));
            await scheduler.SetTriggerStatusAsync(trigger.Id, TriggerStatus.Deleted, ct);
            Assert.Equal(0, await Repair(job.Id));
            Assert.Equal(TriggerStatus.Deleted, Assert.Single(await scheduler.ListTriggersAsync(job.Id, ct)).Status);
            await app.StopAsync(ct);
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>无人值守安装没有显式勾选，不得写入任何示例或定时规则。</summary>
    /// <returns>自动安装后调度器中的任务和规则计数检查。</returns>
    [Fact]
    public async Task AutomaticInstallationDoesNotSeedSamples()
    {
        try
        {
            await using var app = await Start(auto: true);
            var snapshot = await app.Services.GetRequiredService<IScheduler>().GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(0, snapshot.Jobs);
            Assert.Equal(0, snapshot.Triggers);
            await app.StopAsync();
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>持久化实例的示例只在首装时创建。重启必须保留原任务和管理员的暂停操作。</summary>
    /// <returns>验证重启前后的任务标识、版本和状态。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task PersistentSampleIsNotRecreatedOnRestart()
    {
        const string key = "joborbit.example.sales";
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL") ?? throw new InvalidOperationException("Set ES_TEST_MYSQL.");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        try
        {
            JobRecord paused;
            Guid triggerId;
            await using (var app = await Start(connection))
            {
                var user = new Browser(app.GetTestClient());
                await user.State();
                Assert.Equal(HttpStatusCode.NoContent, await user.Post("login", _password));
                await user.State();
                Assert.Equal(HttpStatusCode.NoContent, await user.Initialize(key));
                var scheduler = app.Services.GetRequiredService<IScheduler>();
                var job = Assert.Single(await scheduler.ListJobsAsync(ct), j => j.Definition.Key == key);
                triggerId = Assert.Single(await scheduler.ListTriggersAsync(job.Id, ct)).Id;
                paused = await scheduler.SetJobStatusAsync(job.Id, JobStatus.Paused, ct);
                await app.StopAsync(ct);
            }
            await using var restored = await Start(connection, restart: true);
            var engine = restored.Services.GetRequiredService<IScheduler>();
            var jobs = await engine.ListJobsAsync(ct);
            var sample = Assert.Single(jobs, j => j.Definition.Key == key);
            Assert.Equal((paused.Id, paused.Version, JobStatus.Paused), (sample.Id, sample.Version, sample.Status));
            Assert.Equal(triggerId, Assert.Single(await engine.ListTriggersAsync(sample.Id, ct)).Id);
            await restored.StopAsync(ct);
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>连接失败时宿主仍能提供状态页，不向浏览器回传连接字符串或异常详情。</summary>
    /// <returns>验证重试入口、错误隔离及停机取消。</returns>
    [Fact]
    public async Task BrokenStorageLeavesSetupAvailable()
    {
        try
        {
            await using var app = await Start("Server=127.0.0.1;Port=1;Database=private_db;Password=never-return;ConnectionTimeout=1");
            var user = new Browser(app.GetTestClient());
            await user.State();
            await user.Post("login", _password);
            await user.State();
            for (var i = 0; i < 2; i++)
            {
                if (i == 0)
                    Assert.Equal(HttpStatusCode.NoContent, await user.Initialize("joborbit.example.sales"));
                else
                {
                    // 连接失败后的重试仍按首次选择执行，其他页面不能把它换成另一批任务。
                    Assert.Equal(HttpStatusCode.Conflict, await user.Initialize("joborbit.example.monitor"));
                    Assert.Equal(HttpStatusCode.NoContent, await user.Post("initialize"));
                }
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var response = await user.Client.GetAsync("/ops/auth/progress", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
                while (await reader.ReadLineAsync(timeout.Token) is { } line)
                {
                    Assert.DoesNotContain("private_db", line);
                    Assert.DoesNotContain("never-return", line);
                    if (line.Contains("retry")) break;
                }
                Assert.Equal("retry", await user.State());
                var log = app.Services.GetRequiredService<JobOrbitWorkLog>().Current();
                Assert.Equal("retry", log.State);
                Assert.Equal(i + 1, log.Entries.Count(e => e.Level == "Error"));
                Assert.DoesNotContain("private_db", JsonSerializer.Serialize(log));
                Assert.DoesNotContain("never-return", JsonSerializer.Serialize(log));
            }
            await app.StopAsync();
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }
}
