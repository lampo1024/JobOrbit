using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace JobOrbit.Dashboard;

/// <summary>
/// 首装和任务管理示例共用的本地处理器。目录只由服务端构建，页面不能指定处理器、参数或网络地址。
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
    /// <returns>具有唯一任务标识、可供首装和后续补选的服务端目录。</returns>
    internal static InitializationSample[] Catalog(IServiceProvider services)
    {
        var registry = services.GetRequiredService<JobRegistry>();
        var options = new List<InitializationSample>();
        if (!registry.Contains(Handler) || registry.GetHandler(Handler) == typeof(SetupExamples))
        {
            // 已安装的 MySQL 节点也需能执行之前选中的任务。登记处理器本身不会写库或启动任务。
            if (!registry.Contains(Handler)) registry.Add(Handler, typeof(SetupExamples), selectable: false);
            // 不在构造目录时计算绝对时间，首轮从管理员实际添加成功时起算。
            options.Add(new(new(Sales, Handler, "订单金额汇总", "内置示例"), "每 30 秒计算模拟订单总额和均价，共 3 次",
                TriggerDefinition.Rate(30) with { MaxFires = 3 }));
            options.Add(new(new(Reminder, Handler, "延迟提醒", "内置示例"), "10 秒后执行一次，预约 30 秒后的提醒",
                TriggerDefinition.Rate(10) with { MaxFires = 1 }));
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

    /// <summary>后续添加只允许指定目录中的标识，不接收客户端传入的执行参数。</summary>
    private sealed record SampleRequest(string[]? SampleKeys, Dictionary<string, Guid>? TriggerTargets = null);

    /// <summary>与其他任务写操作共用面板的授权复核、防伪校验与审计。</summary>
    /// <param name="api">已应用管理权限过滤器的路由组。</param>
    /// <param name="catalog">当前宿主的完整目录。</param>
    /// <param name="identity">内置账号的内存示例恢复记录，宿主认证时为空。</param>
    internal static void MapSamples(RouteGroupBuilder api, InitializationSample[] catalog, DashboardIdentity? identity)
    {
        api.MapGet("/jobs/samples", async (SchedulerEngine engine, CancellationToken ct) =>
        {
            var states = await engine.SampleStatesAsync(catalog, ct);
            return catalog.Where(x => states.ContainsKey(x.Definition.Key)).Select(x => new
            {
                x.Definition.Key, x.Definition.Name, x.Definition.Group, x.Description,
                status = states[x.Definition.Key].Status?.ToString(),
                triggerTarget = states[x.Definition.Key].TriggerTarget
            }).ToArray();
        });
        api.MapPost("/jobs/samples", async (SampleRequest request, SchedulerEngine engine, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            if (request.SampleKeys is not { Length: > 0 and <= 100 } keys)
                throw new SchedulerValidationException("每次请选择 1 至 100 个示例任务。");
            var requested = keys.ToHashSet(StringComparer.Ordinal);
            var selected = catalog.Where(x => requested.Contains(x.Definition.Key)).ToArray();
            if (selected.Length != requested.Count || request.TriggerTargets?.Keys.Any(key => !requested.Contains(key)) == true)
                throw new SchedulerValidationException("示例目录已变化，请重新打开后选择。");
            // 一旦进入单写者队列，关闭弹窗或断开请求也不能遗漏内存模式的重启恢复标记。
            ct.ThrowIfCancellationRequested();
            var (added, triggers, repaired) = await engine.AddSamplesAsync(selected, request.TriggerTargets, lifetime.ApplicationStopping);
            var remembered = identity?.RememberSamples(added) ?? true;
            return new { added = added.Length, triggers, repaired, skipped = requested.Count - added.Length - repaired, remembered };
        });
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
