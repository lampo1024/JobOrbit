using JobOrbit.Dashboard;
using JobOrbit;
using JobOrbit.Sample.Scenarios;
using Microsoft.Extensions.Hosting;

// 独立演示不使用 Web 端口、管理凭据或业务数据库，便于在已有示例旁重复运行。
if (args.Contains("--demo", StringComparer.Ordinal))
{
    await ScenarioRunner.RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://127.0.0.1:5080");
builder.Services.Configure<HostOptions>(o =>
{
    o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost;
    o.ShutdownTimeout = TimeSpan.FromSeconds(60);
});
// 从应用程序集发现 DemoJob、LoggingMiddleware、LastWeekdayTriggerRule，HTTP 目标由宿主配置。
builder.AddJobOrbit().AddSampleScenarios();
var app = builder.Build();
app.MapGet("/", (DashboardOptions dashboard) => Results.Ok(new { service = "JobOrbit", dashboard = dashboard.Path }));
app.MapJobOrbit();
app.Run();

/// <summary>通过特性保持已有任务使用的处理器键，执行时由调度器注入日志服务。</summary>
[JobHandler("demo.log")]
public sealed class DemoJob(ILogger<DemoJob> logger) : IScheduledJob
{
    public async ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken ct)
    {
        logger.LogInformation("Demo {Key}, execution {Id}, attempt {Attempt}", context.JobKey, context.ExecutionId, context.Attempt);
        context.Journal.Log("正在执行示例任务");
        context.Journal.Report(50);
        await Task.Delay(TimeSpan.FromSeconds(1), ct);
        // 模拟失败：注册任务时 PayloadJson 设为 {"fail":true}。
        if (context.PayloadJson is { } json)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("fail", out var fail) && fail.ValueKind == System.Text.Json.JsonValueKind.True)
                throw new InvalidOperationException("Demonstration failure");
        }
        context.Journal.SetResult("示例日志已输出");
    }
}
public sealed class LoggingMiddleware(ILogger<LoggingMiddleware> logger) : IJobExecutionMiddleware
{
    public async ValueTask InvokeAsync(JobExecutionContext context, JobExecutionDelegate next, CancellationToken ct)
    {
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["ExecutionId"] = context.ExecutionId, ["JobKey"] = context.JobKey });
        await next(context, ct);
    }
}
