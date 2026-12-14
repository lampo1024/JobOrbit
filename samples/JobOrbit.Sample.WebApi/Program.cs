using JobOrbit.AdminApi;
using JobOrbit.Dashboard;
using Microsoft.AspNetCore.Authentication;
using System.Text.Json.Serialization;
using JobOrbit;
using JobOrbit.Persistence.MySql;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);
// 迁移示例目录时，沿用旧宿主的应用标识才能从同一密钥环解密历史数据。
if (builder.Configuration["Scheduler:DataProtectionApplicationName"] is { Length: > 0 } applicationName)
    builder.Services.AddDataProtection().SetApplicationName(applicationName);
builder.WebHost.UseUrls(builder.Configuration["Urls"] ?? "http://127.0.0.1:5080");
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.Configure<HostOptions>(o =>
{
    o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.StopHost;
    o.ShutdownTimeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddJobOrbit(builder.Configuration)
    .AddHttpJob(builder.Configuration.GetSection("Scheduler:Http:AllowedOrigins").Get<string[]>() ?? [])
    .AddJob<DemoJob>("demo.log").AddMiddleware<LoggingMiddleware>().AddCustomTrigger<LastWeekdayTriggerRule>();
// 示例使用专用 API Key。生产环境建议使用宿主现有的 OIDC/JWT 和 RBAC。
builder.Services.AddAuthentication("SchedulerBrowser")
    .AddScheme<AuthenticationSchemeOptions, SchedulerKeyHandler>("SchedulerBrowser", _ => { })
    .AddScheme<AuthenticationSchemeOptions, SchedulerKeyHandler>("SchedulerKey", _ => { });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("SchedulerAdmin", policy => policy.AddAuthenticationSchemes("SchedulerBrowser").RequireAuthenticatedUser());
    options.AddPolicy("SchedulerApi", policy => policy.AddAuthenticationSchemes("SchedulerKey").RequireAuthenticatedUser());
});
builder.Services.AddJobOrbitDashboard(builder.Configuration);
var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/", () => Results.Ok(new { service = "JobOrbit", dashboard = builder.Configuration["Scheduler:Dashboard:Path"] ?? "/scheduler" }));
app.MapJobOrbitDashboard();
// 仅供非浏览器 API 客户端测试；独立 API 默认不映射。
if (builder.Configuration.GetValue<bool>("SchedulerAdmin:EnableStandaloneApi"))
    app.MapJobOrbitAdmin(policy: "SchedulerApi");
app.Run();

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
