using EventScheduler;
using EventScheduler.Persistence.MySql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
var schedulerBuilder = builder.Services.AddEventScheduler(builder.Configuration).AddJob<ReportJob>("report");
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
