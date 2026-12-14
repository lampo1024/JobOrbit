using JobOrbit;
using JobOrbit.Persistence.MySql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.DataProtection;

var builder = Host.CreateApplicationBuilder(args);
// 迁移示例目录时，沿用旧宿主的应用标识才能从同一密钥环解密历史数据。
if (builder.Configuration["Scheduler:DataProtectionApplicationName"] is { Length: > 0 } applicationName)
    builder.Services.AddDataProtection().SetApplicationName(applicationName);
var schedulerBuilder = builder.Services.AddJobOrbit(builder.Configuration).AddJob<ReportJob>("report");
if (Environment.GetEnvironmentVariable("ES_MYSQL") is { Length: > 0 } mysql)
    schedulerBuilder.UseMySql(mysql);
using var host = builder.Build();
await host.StartAsync();
var scheduler = host.Services.GetRequiredService<IScheduler>();
var jobs = await scheduler.ListJobsAsync();
if (!jobs.Any(j => j.Definition.Key == "daily-report"))
    await scheduler.RegisterAsync(new("daily-report", "report", Name: "每日报表"), TriggerDefinition.Daily("0 0 2 * * *"));
if (!jobs.Any(j => j.Definition.Key == "demo-every-10s"))
    await scheduler.RegisterAsync(new("demo-every-10s", "report"), TriggerDefinition.Rate(10));
await host.WaitForShutdownAsync();

public sealed class ReportJob(ILogger<ReportJob> logger) : IScheduledJob
{
    public ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("Running {JobKey} / {Id}; scheduled at {ScheduledAt}", context.JobKey, context.ExecutionId, context.ScheduledAtUtc);
        return ValueTask.CompletedTask;
    }
}
