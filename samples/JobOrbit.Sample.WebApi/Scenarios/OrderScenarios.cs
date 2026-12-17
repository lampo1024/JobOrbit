namespace JobOrbit.Sample.Scenarios;

/// <summary>演示按钮的参数。付款可指定已有订单，省略时单独创建一笔以免影响其他人的演示。</summary>
public sealed record OrderInput(int TimeoutSeconds = 1800, Guid? OrderId = null);

/// <summary>在内置管理面板模拟业务入口，生产项目的下单服务和支付回调可直接调用 OrderService。</summary>
[JobHandler("demo.orders.actions")]
public sealed class OrderScenarios(OrderService orders) : IScheduledJob<object>
{
    /// <summary>下单、支付和查询共用一份内存订单数据，只更新本次请求对应的订单。</summary>
    /// <param name="context">包含操作标识和可选的临时参数。</param><param name="cancellationToken">取消令牌。</param>
    /// <returns>单笔订单或最近订单列表，交给管理面板展示。</returns>
    public async ValueTask<object> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        if (context.JobKey == "demo.orders.list") return orders.Recent();
        var input = context.PayloadJson == null ? new OrderInput() : context.GetPayload<OrderInput>();
        var orderId = input.OrderId ?? context.ExecutionId;
        if (context.JobKey == "demo.orders.pay" && input.OrderId.HasValue)
            return await orders.PayAsync(orderId, cancellationToken);
        var order = await orders.CreateAsync(orderId, TimeSpan.FromSeconds(input.TimeoutSeconds), cancellationToken);
        context.Journal.Log($"订单 {orderId}，到期检查 {order.ExecutionId}，支付截止 {order.ExpiresAt:O}");
        return context.JobKey == "demo.orders.pay" ? await orders.PayAsync(orderId, cancellationToken) : order;
    }
}
