using Microsoft.Extensions.DependencyInjection;

namespace JobOrbit.Dashboard;

/// <summary>
/// 内置首装示例共用的本地处理器。目录只由服务端构建，页面不能指定处理器、参数或网络地址。
/// 所有演示只生成模拟结果或读取调度计数，不访问宿主业务库。
/// </summary>
/// <param name="scheduler">用于演示单次预约和读取调度器快照。</param>
[JobOrbitIgnore]
internal sealed class SetupExamples(IScheduler scheduler) : IScheduledJob<object>
{
    private const string Handler = "joborbit.example";
    private const string Sales = "joborbit.example.sales";
    private const string Inventory = "joborbit.example.inventory";
    private const string Reminder = "joborbit.example.reminder";
    private const string Monitor = "joborbit.example.monitor";
    private const string Report = "joborbit.example.report";

    /// <summary>汇总内置和宿主提供的选项，保留宿主已声明的业务任务及处理器。</summary>
    /// <param name="services">映射内置面板时已完成注册的宿主服务。</param>
    /// <returns>具有唯一任务标识、可在本次首装中选择的服务端目录。</returns>
    internal static InitializationSample[] Catalog(IServiceProvider services)
    {
        var registry = services.GetRequiredService<JobRegistry>();
        var options = new List<InitializationSample>();
        if (!registry.Contains(Handler))
        {
            // 已安装的 MySQL 节点也需能执行之前选中的任务。登记处理器本身不会写库或启动任务。
            registry.Add(Handler, typeof(SetupExamples), selectable: false);
            options.Add(new(new(Sales, Handler, "订单金额汇总", "内置示例"), "手动执行，计算模拟订单的总额和均价"));
            options.Add(new(new(Reminder, Handler, "延迟提醒", "内置示例"), "手动执行，预约 30 秒后提醒，可查看倒计时"));
            options.Add(new(new(Inventory, Handler, "库存预警", "内置示例"), "每分钟检查模拟库存，共 3 次",
                TriggerDefinition.Rate(60) with { MaxFires = 3 }));
            options.Add(new(new(Monitor, Handler, "队列巡检", "内置示例"), "每轮结束后等 30 秒，记录队列负载，共 3 次",
                TriggerDefinition.Delay(30) with { MaxFires = 3 }));
            if (TimeZoneInfo.TryFindSystemTimeZoneById("Asia/Shanghai", out _))
                options.Add(new(new(Report, Handler, "工作日早报", "内置示例"), "周一至周五上海时间 09:00 生成模拟日报",
                    TriggerDefinition.Daily("0 0 9 * * *", "Asia/Shanghai") with { Calendar = new(Workdays: true) }));
        }
        options.AddRange(services.GetServices<InitializationSample>());
        return options.Where(item => !registry.StartupJobs.ContainsKey(item.Definition.Key) &&
                registry.Contains(item.Definition.HandlerKey))
            .DistinctBy(item => item.Definition.Key, StringComparer.Ordinal).ToArray();
    }

    /// <summary>按示例任务执行小规模计算。延迟提醒使用单独的执行快照，避免递归创建预约。</summary>
    /// <param name="context">当前示例的任务标识、执行标识和参数。</param>
    /// <param name="cancellationToken">调度器取消或超时信号。</param>
    /// <returns>可在执行详情查看的结构化结果。</returns>
    public async ValueTask<object> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (context.JobKey)
        {
            case Sales:
                decimal[] amounts = [128.50m, 89m, 46.80m, 239.90m];
                context.Journal.Log("已读取 4 笔模拟订单");
                return new { 订单数 = amounts.Length, 总额 = amounts.Sum(), 均价 = amounts.Average() };
            case Inventory:
                var stock = new[] { new { 商品 = "咖啡豆", 库存 = 8 }, new { 商品 = "滤纸", 库存 = 36 } };
                return new { 安全库存 = 10, 待补货 = stock.Where(p => p.库存 < 10).ToArray() };
            case Monitor:
                var snapshot = await scheduler.GetSnapshotAsync(cancellationToken);
                return new { snapshot.Pending, snapshot.Running, snapshot.Delayed, snapshot.MaxWorkers };
            case Report:
                return new { 计划时间 = context.ScheduledAtUtc, 模拟订单 = 120, 已发货 = 112, 待发货 = 8 };
            case Reminder when context.PayloadJson == null:
                var id = await scheduler.ScheduleAfterAsync<SetupExamples>(TimeSpan.FromSeconds(30),
                    new { reminder = true }, context.ExecutionId, Reminder, cancellationToken);
                return new { 提示 = "请在「延迟计划」查看倒计时", 执行标识 = id };
            case Reminder:
                return "提醒已送达，请核对今天的模拟订单。";
            default:
                throw new SchedulerValidationException("请选择内置示例任务执行。");
        }
    }
}
