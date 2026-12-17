using JobOrbit;
using JobOrbit.Persistence.MySql;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
var schedulerBuilder = builder.AddJobOrbit();
if (Environment.GetEnvironmentVariable("ES_MYSQL") is { Length: > 0 } mysql)
    schedulerBuilder.UseMySql(mysql);
await builder.Build().RunAsync();

/// <summary>由宿主自动发现，供配置文件中的两个示例计划共用。</summary>
[JobHandler("report")]
public sealed class ReportJob(ILogger<ReportJob> logger) : IScheduledJob
{
    public ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("Running {JobKey} / {Id}; scheduled at {ScheduledAt}", context.JobKey, context.ExecutionId, context.ScheduledAtUtc);
        return ValueTask.CompletedTask;
    }
}
