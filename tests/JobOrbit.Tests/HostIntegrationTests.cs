using System.Net;
using System.Text;
using System.Text.Json;
using JobOrbit.Persistence.MySql;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>由真实宿主装载 JSON、发现测试程序集，覆盖 Worker 与 Web 共用的入口和启动生命周期。</summary>
public sealed class HostIntegrationTests
{
    private static readonly string Application = typeof(HostIntegrationTests).Assembly.GetName().Name!;

    /// <summary>接收容器创建之前的扫描事件，验证日志补发和敏感数据隔离。</summary>
    private sealed class StartupSink : ILoggerProvider, ILogger
    {
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new();
        /// <summary>测试中共用一个接收器。</summary>
        /// <param name="categoryName">宿主日志类别。</param><returns>当前接收器。</returns>
        public ILogger CreateLogger(string categoryName) => this;
        /// <summary>测试无需分配作用域。</summary>
        /// <param name="state">作用域上下文。</param><returns>空作用域。</returns>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        /// <summary>允许捕获所有级别。</summary>
        /// <param name="logLevel">日志级别。</param><returns>始终启用。</returns>
        public bool IsEnabled(LogLevel logLevel) => true;
        /// <summary>仅捕获 JobOrbit 启动事件，排除宿主生命周期日志。</summary>
        /// <param name="logLevel">日志级别。</param><param name="eventId">事件标识。</param>
        /// <param name="state">结构化参数。</param><param name="exception">附带异常。</param><param name="formatter">消息格式化器。</param>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (eventId.Name == "JobOrbitStartup") Lines.Enqueue(formatter(state, exception));
        }
        /// <summary>接收器不占用外部资源。</summary>
        public void Dispose() { }
    }

    /// <summary>归档目录不可写时继续提供内存日志和宿主日志，手动任务参数不进入任何启动摘要。</summary>
    /// <returns>校验独立 Worker 的启动和关闭。</returns>
    [Fact]
    public async Task StartupJournalSurvivesUnavailableDirectory()
    {
        var file = Path.GetTempFileName();
        try
        {
            var sink = new StartupSink();
            var builder = Worker();
            builder.Logging.ClearProviders().SetMinimumLevel(LogLevel.Information).AddProvider(sink);
            builder.AddJobOrbit(o => o.WorkLogDirectory = file)
                .AddStartupJob(new("manual-plan", "Noop", PayloadJson: """{"token":"do-not-collect"}"""));
            using var host = builder.Build();
            await host.StartAsync();
            var log = host.Services.GetRequiredService<JobOrbitWorkLog>();
            var run = Assert.Single(log.Recent());
            Assert.Equal("ready", run.State);
            Assert.Contains(run.Entries, item => item.Level == "Warning" && item.Stage == "归档");
            Assert.Single(sink.Lines, line => line.Contains("开始扫描程序集 JobOrbit.Tests"));
            Assert.Contains(sink.Lines, line => line.Contains("manual-plan") && line.Contains("代码"));
            Assert.DoesNotContain(sink.Lines, line => line.Contains("do-not-collect"));
            Assert.DoesNotContain("do-not-collect", JsonSerializer.Serialize(run));
            await host.StopAsync();
        }
        finally { File.Delete(file); }
    }

    /// <summary>模拟连续部署中的重复声明失败，检查工作日志只保留最近十次启动且没有半写的临时文件。</summary>
    [Fact]
    public void RegistrationFailuresAreBoundedAndReadableOnRestart()
    {
        var folder = Path.Combine(Path.GetTempPath(), "joborbit-log-" + Guid.NewGuid().ToString("N"));
        try
        {
            for (var attempt = 0; attempt < 11; attempt++)
            {
                var invalid = Worker("""{ "JobOrbit": { "Jobs": [ { "Key": "plan" } ] } }""");
                Assert.Throws<InvalidOperationException>(() => invalid.AddJobOrbit(o => o.WorkLogDirectory = folder));
            }
            var builder = Worker();
            builder.AddJobOrbit(o => o.WorkLogDirectory = folder);
            using var host = builder.Build();
            var runs = host.Services.GetRequiredService<JobOrbitWorkLog>().Recent();
            Assert.Equal(10, runs.Length);
            Assert.Equal(10, runs.DistinctBy(r => r.Id).Count());
            Assert.All(runs.Skip(1), r => Assert.Equal("failed", r.State));
            Assert.Single(Directory.GetFiles(folder));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    // 明确指定业务程序集，避免在测试运行器中扫描 testhost 及它的所有依赖。
    private static HostApplicationBuilder Worker(string json = "{}")
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ApplicationName = Application });
        builder.Configuration.AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json)));
        return builder;
    }

    /// <summary>检查默认命名、特性、重复扫描、内置处理器和真实执行链，保证业务类型只被解析一次。</summary>
    /// <returns>完成一次由配置声明的事件任务执行。</returns>
    [Fact]
    public async Task DiscoveryExecutesConfiguredJobsWithMiddlewareAndCustomRules()
    {
        var builder = Worker("""
            { "JobOrbit": {
                "MaxWorkers": 2, "MaxClockWait": "00:02:00",
                "Http": { "AllowedOrigins": ["https://example.org"] },
                "Scan": { "Assemblies": ["JobOrbit.Tests", "JobOrbit.Core"] },
                "Jobs": [
                    { "Key": "report", "HandlerKey": "ResultJob", "Priority": 3, "Retry": { "MaxAttempts": 2 },
                      "Tags": ["日报"], "Trigger": { "Kind": "Event", "EventKey": "received" } },
                    { "Key": "custom", "HandlerKey": "Noop", "Trigger": { "Kind": "Custom", "CustomKey": "next-day" } }
                ]
            } }
            """);
        builder.AddJobOrbit(o => o.MaxWorkers = 3).AddJobsFromAssemblies(typeof(HostIntegrationTests).Assembly);
        using var host = builder.Build();
        await host.StartAsync();
        var options = host.Services.GetRequiredService<SchedulerOptions>();
        Assert.Equal(3, options.MaxWorkers);
        Assert.Equal(TimeSpan.FromMinutes(2), options.MaxClockWait);
        var registry = host.Services.GetRequiredService<JobRegistry>();
        Assert.Equal(typeof(HttpJob), registry.GetHandler("http"));
        Assert.False(registry.Contains(nameof(HttpJob)));
        Assert.False(registry.Contains(nameof(Ignored)));
        Assert.Equal(typeof(Plan), registry.GetHandler("plan"));
        Assert.Single(host.Services.GetServices<ICustomTriggerRule>());
        var startup = host.Services.GetRequiredService<JobOrbitWorkLog>().Current();
        Assert.Equal("ready", startup.State);
        Assert.Equal(Enumerable.Range(1, startup.Entries.Length), startup.Entries.Select(e => e.Sequence));
        Assert.Contains(startup.Entries, e => e.Stage == "扫描" && e.Message.Contains("JobOrbit.Tests 扫描完成") && e.DurationMs >= 0);
        Assert.Contains(startup.Entries, e => e.Message.Contains("重复程序集"));
        Assert.Single(startup.Entries, e => e.Message.Contains("任务处理器 plan →"));
        Assert.Contains(startup.Entries, e => e.Message.Contains("已提交 3 个新任务"));
        Assert.DoesNotContain("example.org", JsonSerializer.Serialize(startup));
        var scheduler = host.Services.GetRequiredService<IScheduler>();
        var jobs = await scheduler.ListJobsAsync();
        Assert.Equal(3, jobs.Count);
        var plan = jobs.Single(j => j.Definition.Key == "plan");
        Assert.Equal(TriggerKind.Cron, Assert.Single(await scheduler.ListTriggersAsync(plan.Id)).Definition.Kind);
        var id = Assert.Single(await scheduler.PublishEventAsync("received", Guid.NewGuid()));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (await scheduler.GetExecutionAsync(id, timeout.Token) is not { IsTerminal: true })
            await Task.Delay(10, timeout.Token);
        var execution = await scheduler.GetExecutionAsync(id);
        Assert.Equal(ExecutionStatus.Succeeded, execution!.Status);
        var report = Assert.Single(execution.Attempts).Report!;
        Assert.Contains("9007199254740993", report.Result);
        Assert.Single(report.Logs, entry => entry.Message == "执行管道");
        Assert.Equal(3, execution.Snapshot.Priority);
        Assert.Equal(2, execution.Snapshot.Retry!.MaxAttempts);
        Assert.Equal("日报", Assert.Single(execution.Snapshot.Tags));
        await host.StopAsync();
    }

    /// <summary>复用存储模拟二次部署，保护面板对任务和触发器的管理操作。</summary>
    /// <returns>对照两次启动后的标识、规则与状态。</returns>
    [Fact]
    public async Task RestartPreservesPausedEditedAndDeletedJobs()
    {
        await using var store = new MemorySchedulerStore();
        const string json = """
            { "Scheduler": { "MaxWorkers": 2, "Jobs": [ { "Key": "Noop", "IntervalSeconds": 600 } ] } }
            """;
        Guid planId;
        using (var first = Build())
        {
            await first.StartAsync();
            var scheduler = first.Services.GetRequiredService<IScheduler>();
            var jobs = await scheduler.ListJobsAsync();
            var plan = jobs.Single(j => j.Definition.Key == "plan");
            planId = plan.Id;
            await scheduler.UpdateJobAsync(plan.Id, plan.Definition with { Name = "已编辑" });
            await scheduler.SetJobStatusAsync(plan.Id, JobStatus.Paused);
            await scheduler.SetJobStatusAsync(jobs.Single(j => j.Definition.Key == "Noop").Id, JobStatus.Deleted);
            await first.StopAsync();
        }
        using var second = Build();
        await second.StartAsync();
        Assert.Equal(2, second.Services.GetRequiredService<SchedulerOptions>().MaxWorkers);
        var restored = second.Services.GetRequiredService<IScheduler>();
        var startup = second.Services.GetRequiredService<JobOrbitWorkLog>().Current();
        Assert.Contains(startup.Entries, e => e.Message.Contains("保留已有 2 条"));
        Assert.DoesNotContain(startup.Entries, e => e.Message.Contains("已提交"));
        var records = await restored.ListJobsAsync();
        Assert.Equal(2, records.Count);
        var saved = records.Single(j => j.Id == planId);
        Assert.Equal("已编辑", saved.Definition.Name);
        Assert.Equal(JobStatus.Paused, saved.Status);
        Assert.Single(await restored.ListTriggersAsync(planId));
        Assert.Equal(JobStatus.Deleted, records.Single(j => j.Definition.Key == "Noop").Status);
        await second.StopAsync();

        IHost Build()
        {
            var builder = Worker(json);
            builder.AddJobOrbit().UseStore(_ => store);
            return builder.Build();
        }
    }

    /// <summary>校验整个批次失败时，连首个合法任务也不能写入存储。</summary>
    /// <returns>验证启动异常与失败后重新打开的存储快照。</returns>
    [Fact]
    public async Task InvalidPlanCannotLeavePartialState()
    {
        await using var store = new MemorySchedulerStore();
        var builder = Worker("""
            { "JobOrbit": { "Jobs": [ { "Key": "Noop" }, { "Key": "missing" } ] } }
            """);
        builder.AddJobOrbit().UseStore(_ => store);
        using var host = builder.Build();
        var error = await Assert.ThrowsAsync<SchedulerValidationException>(() => host.StartAsync());
        Assert.Contains("missing", error.Message);
        var log = host.Services.GetRequiredService<JobOrbitWorkLog>().Current();
        Assert.Equal("failed", log.State);
        Assert.Contains(log.Entries, e => e.Level == "Error" && e.Message.Contains("本批次未提交"));
        Assert.DoesNotContain(log.Entries, e => e.Stage == "就绪");
        var snapshot = await store.OpenAsync(default);
        Assert.Empty(snapshot.Jobs);
        Assert.Empty(snapshot.Triggers);
    }

    /// <summary>读取宿主 JSON 中各类独立的保留天数，验证控制台覆盖与恢复默认都不会误删其他分类。</summary>
    /// <returns>核对预设、显式关闭、跨日时段以及面板回退。</returns>
    [Fact]
    public async Task MaintenanceConfigurationUsesPerTableOverrides()
    {
        var builder = Worker("""
            { "JobOrbit": {
                "Scan": { "Enabled": false }, "Storage": { "Provider": "Memory" },
                "AutomaticTiering": true, "MaintenanceTimeZone": "UTC",
                "MaintenanceWindowStart": "23:00:00", "MaintenanceWindowEnd": "02:00:00",
                "Retention": { "Audit": 180, "Alerts": 15, "Logs": 3, "OperationLogs": 21,
                    "SpaceSamples": 60, "ArchiveCopies": 120, "Failure": 0 }
            } }
            """);
        builder.AddJobOrbit().AddJob<Ignored>("manual");
        using var host = builder.Build();
        await host.StartAsync();
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        var initial = await engine.MaintenanceAsync();
        Assert.True(initial.Policy.Enabled && initial.Policy.Archive);
        Assert.Equal("23:00:00 – 02:00:00 · UTC", initial.Window);
        Assert.Equal(7, initial.Policy.Success);
        Assert.Equal(0, initial.Policy.Failure);
        Assert.Equal(180, initial.Policy.Audit);
        Assert.Equal(15, initial.Policy.Alerts);
        Assert.Equal(3, initial.Policy.Logs);
        Assert.Equal(21, initial.Policy.OperationLogs);
        Assert.Equal(60, initial.Policy.SpaceSamples);
        Assert.Equal(120, initial.Policy.ArchiveCopies);
        var changed = await engine.ChangeMaintenanceAsync(new(initial.Version, initial.Policy with { OperationLogs = 0 }));
        Assert.Equal(0, changed.Policy.OperationLogs);
        Assert.Equal(180, changed.Policy.Audit);
        var reset = await engine.ChangeMaintenanceAsync(new(changed.Version, Reset: true));
        Assert.Equal(initial.Policy, reset.Policy);
        await host.StopAsync();
    }

    /// <summary>关闭扫描时保留手工入口，验证默认连接名和独立模块扫描开关。</summary>
    [Fact]
    public void ExplicitRegistrationsAndExternalModulesCanBeSelected()
    {
        var builder = Worker("""
            { "JobOrbit": { "Scan": { "Enabled": false } }, "ConnectionStrings": { "JobOrbit": "Server=localhost;Database=sample" } }
            """);
        builder.AddJobOrbit().AddJob<Ignored>("manual");
        using var host = builder.Build();
        Assert.IsType<MySqlSchedulerStore>(host.Services.GetRequiredService<ISchedulerStore>());
        Assert.Equal("manual", Assert.Single(host.Services.GetRequiredService<JobRegistry>().Keys));

        var other = Worker("""{ "JobOrbit": { "Scan": { "IncludeApplication": false, "Assemblies": ["JobOrbit.Tests"] } } }""");
        other.AddJobOrbit();
        using var modules = other.Build();
        var registry = modules.Services.GetRequiredService<JobRegistry>();
        Assert.True(registry.Contains("plan"));
        Assert.False(registry.Contains("http"));
    }

    /// <summary>配置冲突和重复处理器必须在宿主构建前暴露，避免错用数据库或意外执行计划。</summary>
    [Fact]
    public void AmbiguousRegistrationsAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() => Worker("""
            { "Scheduler": { "MaxWorkers": 3 }, "JobOrbit": { "MaxWorkers": 4 } }
            """).AddJobOrbit());
        Assert.Throws<InvalidOperationException>(() => Worker("""
            { "JobOrbit": { "Jobs": [ { "Key": "plan", "IntervalSeconds": 60 } ] } }
            """).AddJobOrbit());
        Assert.Throws<InvalidOperationException>(() => Worker("""
            { "JobOrbit": { "Scan": { "Assemblies": ["../untrusted.dll"] } } }
            """).AddJobOrbit());
        Assert.Throws<InvalidOperationException>(() => Worker("""
            { "JobOrbit": { "Jobs": [ { "Key": "Noop", "Cron": "* * * * *", "IntervalSeconds": 60 } ] } }
            """).AddJobOrbit());
        var scheduler = new ServiceCollection().AddJobOrbit().AddJob<Ignored>("plan");
        Assert.Throws<InvalidOperationException>(() => scheduler.AddJobsFromAssemblies(typeof(Plan).Assembly));
    }

    /// <summary>测试内嵌面板对宿主鉴权策略的复用，确保宿主自己的枚举格式不变。</summary>
    /// <param name="customPolicy">是否由宿主覆盖默认管理员角色。</param>
    /// <returns>验证匿名访问、普通身份、宿主授权和 API 的序列化。</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DashboardHonorsHostAuthorizationAndJson(bool customPolicy)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = Application });
        builder.WebHost.UseTestServer();
        builder.Configuration["JobOrbit:Dashboard:Path"] = "/ops";
        builder.Configuration["JobOrbit:Authentication:Mode"] = "Host";
        builder.AddJobOrbit();
        builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions,
            ConfigurationAndDashboardTests.TestAuth>("Test", _ => { });
        if (customPolicy)
            builder.Services.AddAuthorization(o => o.AddPolicy("SchedulerAdmin", p => p.RequireAuthenticatedUser()));
        await using var app = builder.Build();
        app.MapJobOrbit();
        app.MapGet("/host", () => new { day = DayOfWeek.Monday });
        await app.StartAsync();
        using var client = app.GetTestClient();
        Assert.Equal("""{"day":1}""", await client.GetStringAsync("/host"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/job-orbit/")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/ops/api/jobs")).StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        if (customPolicy)
        {
            using var jobs = JsonDocument.Parse(await client.GetStringAsync("/ops/api/jobs"));
            Assert.Equal("Active", jobs.RootElement[0].GetProperty("status").GetString());
            using var report = JsonDocument.Parse(await client.GetStringAsync("/ops/api/inspection"));
            Assert.Equal("plan", report.RootElement.GetProperty("jobs")[0].GetProperty("key").GetString());
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/ops/api/jobs")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/ops/api/inspection")).StatusCode);
        }
    }

    /// <summary>只运行调度器的应用可禁用路由，启用路由时缺少认证应给出明确错误。</summary>
    /// <param name="enabled">配置是否允许管理路由。</param>
    /// <returns>验证面板不能意外匿名开放。</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnauthenticatedWebHostCanRunWithoutDashboard(bool enabled)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = Application });
        builder.WebHost.UseTestServer();
        builder.Configuration["JobOrbit:Dashboard:Enabled"] = enabled.ToString();
        builder.Configuration["JobOrbit:Authentication:Mode"] = "Host";
        builder.AddJobOrbit();
        await using var app = builder.Build();
        if (enabled)
            Assert.Contains("AddAuthentication", Assert.Throws<InvalidOperationException>(() => app.MapJobOrbit()).Message);
        else app.MapJobOrbit();
        await app.StartAsync();
        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/job-orbit/")).StatusCode);
    }

    /// <summary>通过特性声明计划，验证程序集被多次指定时只创建一个任务。</summary>
    [JobHandler("plan", Cron = "0 0 2 * * *")]
    public sealed class Plan : IScheduledJob
    {
        /// <inheritdoc/>
        public ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    /// <summary>此处理器只用于手工注册，不能通过扫描进入注册表。</summary>
    [JobOrbitIgnore]
    public sealed class Ignored : IScheduledJob
    {
        /// <inheritdoc/>
        public ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    /// <summary>记录管道经过次数，以检测扫描导致的重复中间件。</summary>
    public sealed class JournalMiddleware : IJobExecutionMiddleware
    {
        /// <inheritdoc/>
        public ValueTask InvokeAsync(JobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken)
        {
            context.Journal.Log("执行管道");
            return next(context, cancellationToken);
        }
    }

    /// <summary>最小自定义规则，供配置中的 CustomKey 引用。</summary>
    public sealed class NextDay : ICustomTriggerRule
    {
        public string Key => "next-day";
        /// <inheritdoc/>
        public DateTimeOffset? Next(TriggerDefinition definition, DateTimeOffset afterUtc) => afterUtc.AddDays(1);
        /// <inheritdoc/>
        public DateTimeOffset? Latest(TriggerDefinition definition, DateTimeOffset firstDueUtc, DateTimeOffset nowUtc) =>
            firstDueUtc <= nowUtc ? firstDueUtc.AddDays((nowUtc - firstDueUtc).Days) : null;
    }
}
