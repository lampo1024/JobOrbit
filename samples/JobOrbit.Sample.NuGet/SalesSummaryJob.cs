using System.Text.Json;

namespace JobOrbit.Sample.NuGet;

/// <summary>
/// 订单汇总处理器。JobOrbit 通过 IScheduledJob 的泛型契约将汇总结果写入执行历史，
/// 任务参数只包含示例金额，方便在管理面板修改后重新执行。
/// </summary>
public sealed class SalesSummaryJob : IScheduledJob<SalesSummary>
{
    public const string HandlerKey = "demo.sales";

    /// <summary>汇总本次任务快照中的订单金额，并将处理进度写入执行日志。</summary>
    /// <param name="context">携带订单金额 JSON 数组和本次执行的日志对象。</param>
    /// <param name="cancellationToken">在任务被取消或超时时终止处理。</param>
    /// <returns>订单数、合计金额和四舍五入到分的平均金额。</returns>
    public async ValueTask<SalesSummary> ExecuteWithResultAsync(
        JobExecutionContext context, CancellationToken cancellationToken)
    {
        var amounts = JsonSerializer.Deserialize<decimal[]>(context.PayloadJson ?? "[]");
        if (amounts is not { Length: > 0 } || amounts.Any(amount => amount < 0))
            throw new ArgumentException("请提供非空的订单金额数组，金额不能为负数。");

        context.Journal.Log($"已读取 {amounts.Length} 笔订单。");
        context.Journal.Report(30);
        // 模拟等待上游对账，便于在“运行中任务”页面观察进度和尝试取消。
        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);

        var total = amounts.Sum();
        var average = decimal.Round(total / amounts.Length, 2, MidpointRounding.AwayFromZero);
        context.Journal.Log($"订单总额 {total:F2} 元，平均金额 {average:F2} 元。");
        context.Journal.Report(100);
        return new SalesSummary(amounts.Length, total, average);
    }
}

/// <summary>SalesSummaryJob 的返回值，由 JobOrbit 序列化后展示在执行详情中。</summary>
/// <param name="OrderCount">本批订单数。</param>
/// <param name="TotalAmount">订单金额总和，单位为元。</param>
/// <param name="AverageAmount">平均每单金额，单位为元。</param>
public sealed record SalesSummary(int OrderCount, decimal TotalAmount, decimal AverageAmount);
