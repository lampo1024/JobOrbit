namespace JobOrbit.Sample.Scenarios;

/// <summary>演示订单的不可变快照。预约标识供支付回调撤销检查，过期时间在下单时固定。</summary>
public sealed record DemoOrder(Guid OrderId, DateTimeOffset ExpiresAt, string State, Guid? ExecutionId = null);

/// <summary>预约只保存订单标识。处理器必须从订单服务获取最新状态，不能信任半小时前的快照。</summary>
public sealed record CheckPayment(Guid OrderId);

/// <summary>
/// 模拟业务订单服务，供下单、支付回调与到期处理器共用。真实系统应用数据库条件更新代替进程内锁，
/// 并将订单和待投递的超时检查消息写入同一业务事务。
/// </summary>
public sealed class OrderService(IScheduler scheduler, TimeProvider clock)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, DemoOrder> _orders = [];
    // 定时查询和到期复查只需要最近 20 笔订单，避免每次反转完整的历史订单集合。
    private readonly Queue<Guid> _recent = new();

    /// <summary>创建订单并按原始支付截止时间预约，重投同一订单不会延长支付窗口。</summary>
    /// <param name="orderId">业务订单的唯一标识，也用作预约去重标识。</param>
    /// <param name="timeout">支付窗口，默认 30 分钟，演示可缩短至数秒。</param>
    /// <param name="ct">调用方取消令牌。</param><returns>附带预约标识的订单快照。</returns>
    public async Task<DemoOrder> CreateAsync(Guid orderId, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var window = timeout ?? TimeSpan.FromMinutes(30);
        if (orderId == Guid.Empty || window < TimeSpan.FromSeconds(1) || window > TimeSpan.FromDays(1))
            throw new ArgumentException("演示订单需要有效标识，支付窗口为 1 秒至 24 小时。");
        DemoOrder order;
        lock (_gate)
        {
            if (!_orders.TryGetValue(orderId, out order!))
            {
                _orders[orderId] = order = new(orderId, clock.GetUtcNow() + window, "待支付");
                _recent.Enqueue(orderId);
                if (_recent.Count > 20) _recent.Dequeue();
            }
            if (order.ExecutionId.HasValue) return order;
        }

        // 提交重试可能发生在订单创建很久之后，因此以订单原始截止时间为准。
        var reservation = await scheduler.ScheduleAtAsync<ExpireUnpaidOrder>(
            order.ExpiresAt, new CheckPayment(orderId), requestId: orderId, ct: ct);
        lock (_gate)
            _orders[orderId] = order = _orders[orderId] with { ExecutionId = reservation };
        // 支付回调有可能先于预约回执到达。不能持有业务锁等待调度器。
        if (order.State == "已支付") await scheduler.CancelExecutionAsync(reservation, ct);
        return order;
    }

    /// <summary>模拟收到支付成功回调，先原子确认付款，再取消冗余的到期检查。</summary>
    /// <param name="orderId">已创建的演示订单。</param><param name="ct">取消令牌。</param>
    /// <returns>支付结果。超过支付截止时间或已关闭的订单不会重新开启。</returns>
    public async Task<DemoOrder> PayAsync(Guid orderId, CancellationToken ct = default)
    {
        DemoOrder order;
        lock (_gate)
        {
            if (!_orders.TryGetValue(orderId, out order!)) throw new InvalidOperationException("演示订单不存在。");
            if (order.State == "待支付" && clock.GetUtcNow() < order.ExpiresAt)
                _orders[orderId] = order = order with { State = "已支付" };
            if (order.State != "已支付") throw new InvalidOperationException("订单已过支付截止时间。");
        }
        if (order.ExecutionId is { } id) await scheduler.CancelExecutionAsync(id, ct);
        return order;
    }

    /// <summary>与付款互斥的条件更新。即使撤销信号迟到、任务重试或人工重放，也不能误关已付款订单。</summary>
    /// <param name="orderId">从预约中取得的订单标识。</param><returns>实际发生的状态变化或跳过原因。</returns>
    public string Expire(Guid orderId)
    {
        lock (_gate)
        {
            if (!_orders.TryGetValue(orderId, out var order)) return "演示订单不存在，未执行取消";
            if (order.State != "待支付") return $"订单 {orderId} {order.State}，无需取消";
            if (order.ExpiresAt > clock.GetUtcNow()) return "尚未到期，未执行取消";
            _orders[orderId] = order with { State = "已取消" };
            return $"订单 {orderId} 超时未支付，已自动取消";
        }
    }

    /// <summary>在同一锁内复制演示订单，避免查询时支付线程正在更新集合。</summary>
    /// <returns>最近创建的 20 笔订单，按创建顺序倒序排列。</returns>
    public DemoOrder[] Recent()
    {
        lock (_gate) return _recent.Reverse().Select(id => _orders[id]).ToArray();
    }
}

/// <summary>JobOrbit 到期后从依赖注入容器解析此处理器，使用订单服务核验业务状态。</summary>
[JobHandler("demo.orders.expire")]
public sealed class ExpireUnpaidOrder(OrderService orders) : IScheduledJob<string>
{
    /// <summary>只尝试关闭仍未支付的到期订单，处理结果在执行历史可查。</summary>
    /// <param name="context">包含订单标识的执行快照。</param><param name="cancellationToken">协作取消令牌。</param>
    /// <returns>本次检查的业务结果。</returns>
    public ValueTask<string> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.PayloadJson != null)
            return ValueTask.FromResult(orders.Expire(context.GetPayload<CheckPayment>().OrderId));
        if (context.TriggerId == null)
            return ValueTask.FromResult("请先执行「下单」演示，到期检查会由订单服务自动预约。");

        // 定时复查不携带订单 ID。只核对最近一批，仍由 Expire 在锁内复核截止时间及付款状态。
        var pending = orders.Recent().Where(order => order.State == "待支付").ToArray();
        return ValueTask.FromResult(pending.Length == 0
            ? "最近 20 笔模拟订单中没有待支付订单。"
            : string.Join("；", pending.Select(order => orders.Expire(order.OrderId))));
    }
}
