namespace JobOrbit.Sample.Scenarios;

/// <summary>为源代码 Web 示例和独立命令行演示提供相同的入口。所有按钮都复用 JobOrbit 原有的权限与执行历史。</summary>
public static class SampleScenarios
{
    /// <summary>Web 首装由管理员选择入口，独立命令行演示才自动准备全部任务。</summary>
    /// <param name="builder">已完成处理器扫描的调度构建器。</param>
    /// <param name="commandLine">独立的 --demo 宿主没有首装界面。</param>
    /// <returns>已注册示例服务的调度构建器。</returns>
    public static SchedulerBuilder AddSampleScenarios(this SchedulerBuilder builder, bool commandLine = false)
    {
        builder.Services.AddSingleton<OrderService>();
        InitializationSample[] options =
        [
            new(new("demo.orders.create", "demo.orders.actions", "下单 · 超时未支付自动取消",
                "订单演示", """{"timeoutSeconds":30}"""), "每分钟下单，30 秒后检查付款，共 3 笔",
                TriggerDefinition.Rate(60) with { MaxFires = 3 }),
            new(new("demo.orders.pay", "demo.orders.actions", "付款 · 撤销超时检查", "订单演示"),
                "每 45 秒新建并支付一笔独立订单，共 3 笔",
                TriggerDefinition.Rate(45) with { MaxFires = 3 }),
            new(new("demo.orders.list", "demo.orders.actions", "查询最近订单", "订单演示"),
                "每 30 秒查询最近 20 笔模拟订单，共 6 次",
                TriggerDefinition.Rate(30) with { MaxFires = 6 }),
            new(new("demo.orders.expire", "demo.orders.expire", "订单到期检查", "订单演示",
                Concurrency: ConcurrencyPolicy.AllowConcurrent), "每 40 秒复查最近订单，共 6 次，单笔预约照常执行",
                TriggerDefinition.Rate(40) with { MaxFires = 6 }),
            new(new("demo.scenarios.start", "demo.scenarios.start", "创建定时任务与事件示例", "调度演示"),
                "15 秒后执行一次，创建 7 种计划并模拟付款事件",
                TriggerDefinition.Rate(15) with { MaxFires = 1 }),
            new(new("demo.reminder", "demo.reminder", "自定义消息提醒", "调度演示",
                Concurrency: ConcurrencyPolicy.AllowConcurrent), "每 30 秒发送一条模拟提醒，共 3 次",
                TriggerDefinition.Rate(30) with { MaxFires = 3 })
        ];
        foreach (var option in options)
        {
            // 命令行由 ScenarioRunner 主动推进订单和事件，并精确核对执行次数。
            if (commandLine) builder.AddStartupJob(option.Definition);
            else builder.Services.AddSingleton(option);
        }
        return builder;
    }
}

/// <summary>通过 IScheduler 在运行时动态创建不同类型的计划。重复点击复用已有计划，保留管理面板上的暂停状态。</summary>
[JobHandler("demo.scenarios.start")]
public sealed class SchedulingScenarios(IScheduler scheduler, TimeProvider clock) : IScheduledJob<object>
{
    /// <summary>演示相对延迟、固定频率、完成后延迟、日历、一次性、事件、成功依赖与扩展规则。</summary>
    /// <param name="context">执行标识同时作为该轮演示的请求标识。</param><param name="cancellationToken">取消令牌。</param>
    /// <returns>本次提醒、事件及创建的计划标识。</returns>
    public async ValueTask<object> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        var ct = cancellationToken;
        var reminder = await scheduler.ScheduleAfterAsync<ReminderJob>(
            TimeSpan.FromSeconds(5), new Reminder("请查看本轮调度演示的执行历史"), requestId: context.ExecutionId, ct: ct);

        // 高频计划只演示三轮。与固定频率不同，固定延迟从上次执行完成后开始计算。
        var rate = await scheduler.ScheduleAsync<DemoStep>("demo.inventory",
            TriggerDefinition.Rate(TimeSpan.FromSeconds(2)) with { MaxFires = 3 },
            name: "库存快照 · 每 2 秒", group: "调度演示", ct: ct);
        var delay = await scheduler.ScheduleAsync<DemoStep>("demo.pull",
            TriggerDefinition.Delay(TimeSpan.FromSeconds(2)) with { MaxFires = 3 },
            name: "拉取数据 · 完成后等 2 秒", group: "调度演示", ct: ct);
        var report = await scheduler.ScheduleAsync<DemoStep>("demo.workday",
            TriggerDefinition.Daily("0 0 9 * * *", "Asia/Shanghai") with { Calendar = new(Workdays: true) },
            name: "工作日早报 · 上海时间 09 点", group: "调度演示", ct: ct);
        var monthly = await scheduler.ScheduleAsync<DemoStep>("demo.month-end",
            new(TriggerKind.Custom, CustomKey: "last-weekday-utc"),
            name: "月末最后一个工作日对账", group: "调度演示", ct: ct);

        // 只在第一次创建时计算绝对时刻，以免再次运行示例时覆盖已经触发的一次性计划。
        var once = (await scheduler.ListJobsAsync(ct)).FirstOrDefault(j => j.Definition.Key == "demo.once")
            ?? await scheduler.ScheduleAsync<DemoStep>("demo.once", TriggerDefinition.Once(clock.GetUtcNow().AddSeconds(4)),
                name: "一次性检查 · 创建后 4 秒", group: "调度演示", ct: ct);

        // 先创建整个依赖链再发布事件，避免前置任务太快完成而漏掉后续通知。
        var pack = await scheduler.ScheduleAsync<DemoStep>("demo.pack", TriggerDefinition.OnEvent("demo.paid"),
            name: "收到付款事件 · 模拟打包", group: "调度演示", ct: ct);
        var notify = await scheduler.ScheduleAsync<DemoStep>("demo.notify", TriggerDefinition.AfterSuccess("demo.pack"),
            name: "打包成功 · 模拟通知发货", group: "调度演示", ct: ct);
        var events = await scheduler.PublishEventAsync("demo.paid", context.ExecutionId, ct);
        return new { reminder, events, plans = new[] { rate, delay, report, monthly, once, pack, notify }
            .Select(job => new { job.Id, job.Definition.Name }).ToArray() };
    }
}

/// <summary>演示独立的强类型参数，避免每次预约都创建不同的任务定义。</summary>
public sealed record Reminder(string Message);

/// <summary>由 SchedulingScenarios 按相对时间预约，仅写入结果，演示不会向外部发送消息。</summary>
[JobHandler("demo.reminder")]
public sealed class ReminderJob : IScheduledJob<string>
{
    /// <summary>从预约快照读取本次提醒。</summary>
    /// <param name="context">本次提醒的执行上下文。</param><param name="cancellationToken">取消令牌。</param>
    /// <returns>在执行详情中展示的文本。</returns>
    public ValueTask<string> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // 手动创建的预约也能直接演示。临时参数可传入自定义提醒，不依赖其他示例先运行。
        var message = context.PayloadJson == null ? null : context.GetPayload<Reminder>().Message;
        return ValueTask.FromResult(string.IsNullOrWhiteSpace(message)
            ? $"延迟提醒已送达，原计划时间 {context.ScheduledAtUtc:O}" : message);
    }
}

/// <summary>供多种触发规则复用的模拟业务处理器，输出实际计划时间便于比较派发节奏。</summary>
[JobHandler("demo.step")]
public sealed class DemoStep : IScheduledJob<string>
{
    /// <summary>模拟短暂的业务耗时，定时与重试均由引擎管理。</summary>
    /// <param name="context">包含当前任务标识与计划时间。</param><param name="cancellationToken">取消令牌。</param>
    /// <returns>仅用于演示的执行结果，不访问真实业务系统。</returns>
    public async ValueTask<string> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        await Task.Delay(300, cancellationToken);
        return context.JobKey switch
        {
            "demo.pack" => "已收到模拟付款事件，打包完成",
            "demo.notify" => "打包成功，已生成模拟发货通知",
            "demo.inventory" => $"库存快照计划时间 {context.ScheduledAtUtc:O}",
            "demo.pull" => $"数据拉取完成，计划时间 {context.ScheduledAtUtc:O}",
            "demo.workday" => "已生成工作日早报",
            "demo.month-end" => "已生成月末对账单",
            _ => "一次性检查完成"
        };
    }
}
