using JobOrbit;
using JobOrbit.Sample.Worker.Orders;
using JobOrbit.Persistence.MySql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
var schedulerBuilder = builder.AddJobOrbit();
var mysql = Environment.GetEnvironmentVariable("ES_MYSQL");
if (!string.IsNullOrWhiteSpace(mysql)) schedulerBuilder.UseMySql(mysql);
var business = Environment.GetEnvironmentVariable("JOBORBIT_DEMO_ORDERS");
if (!string.IsNullOrWhiteSpace(business))
{
    if (string.IsNullOrWhiteSpace(mysql)) throw new InvalidOperationException("订单演示需要指定 ES_MYSQL 调度测试库。");
    var orders = new OrderDemo(business);
    builder.Services.AddSingleton(orders);
    schedulerBuilder.AddJob<CloseUnpaid>("demo.checkout.expire")
        .AddOutbox<CloseUnpaid>(business, "demo.checkout.expire", orders.NeedsCheckAsync);
}
var host = builder.Build();
if (!string.IsNullOrWhiteSpace(business))
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var keys = await host.Services.GetRequiredService<OrderDemo>()
        .SeedAsync(host.Services.GetRequiredService<JobOrbitOutbox<CloseUnpaid>>(), timeout.Token);
    Console.WriteLine($"未付款 {keys[0]}，已付款 {keys[1]}。30 秒后检查处理结果。");
    if (builder.Configuration["OrderDemo:Verify"] == "true")
    {
        using (host)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
            await host.StartAsync(deadline.Token);
            try
            {
                var orders = host.Services.GetRequiredService<OrderDemo>();
                await orders.VerifyAsync(keys, deadline.Token);
            }
            finally { await host.StopAsync(); }
        }
        return;
    }
}
await host.RunAsync();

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
