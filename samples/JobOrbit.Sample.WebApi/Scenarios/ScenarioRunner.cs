namespace JobOrbit.Sample.Scenarios;

/// <summary>命令行演示与 Web 示例共用同一组处理器，在独立内存宿主中验证真实的调度和订单状态变更。</summary>
internal static class ScenarioRunner
{
    /// <summary>运行一笔未付款订单和一笔已付款订单，同时演示所有短周期计划与事件链。</summary>
    /// <returns>演示结果与预期不符时抛出异常，方便本地回归验证。</returns>
    internal static async Task RunAsync()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddJobOrbit().AddJobsFromAssemblies(typeof(ScenarioRunner).Assembly).AddSampleScenarios(commandLine: true);
        using var host = builder.Build();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = limit.Token;
        await host.StartAsync(ct);
        try
        {
            var scheduler = host.Services.GetRequiredService<IScheduler>();
            var orders = host.Services.GetRequiredService<OrderService>();
            var pending = await orders.CreateAsync(Guid.NewGuid(), TimeSpan.FromSeconds(3), ct);
            var paid = await orders.CreateAsync(Guid.NewGuid(), TimeSpan.FromSeconds(3), ct);
            await orders.PayAsync(paid.OrderId, ct);
            Console.WriteLine("两笔订单均已预约 3 秒后检查，第二笔已支付并撤销预约。");
            var start = (await scheduler.ListJobsAsync(ct)).Single(j => j.Definition.Key == "demo.scenarios.start");
            var run = await scheduler.TriggerNowAsync(start.Id, ct: ct);
            var printed = new HashSet<Guid>();
            var expected = new Dictionary<string, int>
            {
                ["demo.orders.expire"] = 2, ["demo.inventory"] = 3, ["demo.pull"] = 3,
                ["demo.reminder"] = 1, ["demo.once"] = 1, ["demo.pack"] = 1, ["demo.notify"] = 1
            };
            // 仅演示程序读取自己内存中的结果，调度器按时间堆唤醒。日历任务只展示计划，不等待下一个工作日。
            while (true)
            {
                var rows = await scheduler.GetHistoryAsync(ct: ct);
                foreach (var row in rows.Where(r => r.IsTerminal && printed.Add(r.Id)).OrderBy(r => r.CompletedAtUtc))
                {
                    Console.WriteLine($"{row.CompletedAtUtc?.ToLocalTime():HH:mm:ss.fff}  {row.Snapshot.Name}  {row.Status}");
                    if (row.Status != (row.Id == paid.ExecutionId ? ExecutionStatus.Cancelled : ExecutionStatus.Succeeded))
                        throw new InvalidOperationException($"演示任务 {row.Snapshot.Key} 未按计划完成，{row.Error}");
                }
                if (printed.Contains(run) && expected.All(item =>
                    rows.Count(r => r.IsTerminal && r.Snapshot.Key == item.Key) == item.Value)) break;
                await Task.Delay(200, ct);
            }

            var recent = orders.Recent();
            foreach (var order in recent) Console.WriteLine($"订单 {order.OrderId}  {order.State}");
            // 模拟取消信号迟到或人工重放，处理器再次检查也不能关闭已支付的订单。
            Console.WriteLine(orders.Expire(paid.OrderId));
            if (recent.Single(o => o.OrderId == pending.OrderId).State != "已取消" ||
                recent.Single(o => o.OrderId == paid.OrderId).State != "已支付")
                throw new InvalidOperationException("订单状态与预期不符。");
            foreach (var job in (await scheduler.ListJobsAsync(ct)).Where(j => j.Definition.Key is "demo.workday" or "demo.month-end"))
            {
                var rule = (await scheduler.ListTriggersAsync(job.Id, ct)).Single();
                Console.WriteLine($"{job.Definition.Name}，下次执行 {rule.NextAtUtc?.ToLocalTime():O}");
            }
        }
        finally { await host.StopAsync(); }
    }
}
