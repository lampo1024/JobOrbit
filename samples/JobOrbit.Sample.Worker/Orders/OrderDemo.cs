using JobOrbit;
using JobOrbit.Persistence.MySql;
using MySqlConnector;

namespace JobOrbit.Sample.Worker.Orders;

/// <summary>在显式指定的业务库模拟订单与付款，发件箱和订单创建共用一次事务。</summary>
public sealed class OrderDemo(string connection)
{
    /// <summary>仅由开启订单演示的 Worker 在启动前调用，不在下单事务中迁移表结构。</summary>
    /// <param name="outbox">订单投递服务。</param><param name="ct">启动令牌。</param>
    /// <returns>创建的一笔未付款订单和一笔已付款订单的标识。</returns>
    public async Task<string[]> SeedAsync(JobOrbitOutbox<CloseUnpaid> outbox, CancellationToken ct)
    {
        await outbox.EnsureSchemaAsync(ct);
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync(ct);
        using var schema = new MySqlCommand("""
            CREATE TABLE IF NOT EXISTS demo_checkout (
                id CHAR(32) NOT NULL PRIMARY KEY, pay_state VARCHAR(16) NOT NULL,
                due_ticks BIGINT NOT NULL, revision INT NOT NULL
            ) ENGINE=InnoDB
            """, db);
        await schema.ExecuteNonQueryAsync(ct);
        var orders = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            var id = Guid.NewGuid();
            var key = id.ToString("N");
            orders.Add(key);
            // 演示缩短为 30 秒，实际订单使用约定的支付截止时间，如下单后 30 分钟。
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            await using var tx = await db.BeginTransactionAsync(ct);
            using var insert = new MySqlCommand("""
                INSERT INTO demo_checkout(id,pay_state,due_ticks,revision) VALUES(@id,'unpaid',@due,1)
                """, db, tx);
            insert.Parameters.AddWithValue("@id", key);
            insert.Parameters.AddWithValue("@due", deadline.UtcTicks);
            await insert.ExecuteNonQueryAsync(ct);
            await outbox.EnqueueAsync(tx, id, new("order", key), deadline, new PaymentCheck(key, 1), ct);
            await tx.CommitAsync(ct);
        }
        // 模拟一笔订单先付款后投递，核对回调将忽略这笔预约。
        using var payment = new MySqlCommand("""
            UPDATE demo_checkout SET pay_state='paid',revision=revision+1
            WHERE id=@id AND pay_state='unpaid' AND due_ticks>@now
            """, db);
        payment.Parameters.AddWithValue("@id", orders[1]);
        payment.Parameters.AddWithValue("@now", DateTimeOffset.UtcNow.UtcTicks);
        await payment.ExecuteNonQueryAsync(ct);
        return orders.ToArray();
    }

    /// <summary>一次性演示只核对本次生成的两笔订单，运行结束后正常停止，不影响其他示例。</summary>
    /// <param name="keys">两笔演示订单。</param><param name="ct">演示运行时限。</param>
    /// <returns>若支付结果被错误覆盖或超时仍未关单则失败。</returns>
    public async Task VerifyAsync(string[] keys, CancellationToken ct)
    {
        await Task.Delay(TimeSpan.FromSeconds(35), ct);
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync(ct);
        using var cmd = new MySqlCommand("""
            SELECT COUNT(*) FROM demo_checkout
            WHERE (id=@first AND pay_state='closed') OR (id=@second AND pay_state='paid')
            """, db);
        cmd.Parameters.AddWithValue("@first", keys[0]);
        cmd.Parameters.AddWithValue("@second", keys[1]);
        if (Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) != 2)
            throw new InvalidOperationException("未通过订单到期和支付保护检查。");
        Console.WriteLine("验证通过。超时订单已关闭，已付款订单保持支付成功。");
    }

    /// <summary>投递前后再次查询订单，即使付款回调早于预约回执也能正确收敛。</summary>
    /// <param name="business">订单业务标识。</param><param name="ct">取消令牌。</param><returns>是否仍未支付。</returns>
    public async Task<bool> NeedsCheckAsync(BusinessReference business, CancellationToken ct)
    {
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync(ct);
        using var cmd = new MySqlCommand("SELECT pay_state FROM demo_checkout WHERE id=@id", db);
        cmd.Parameters.AddWithValue("@id", business.Key);
        return await cmd.ExecuteScalarAsync(ct) is "unpaid";
    }

    /// <summary>用条件更新保护付款竞争、重复执行和已延期的订单。</summary>
    /// <param name="check">订单和业务版本。</param><param name="ct">取消令牌。</param><returns>是否完成关单。</returns>
    public async Task<bool> CloseAsync(PaymentCheck check, CancellationToken ct)
    {
        await using var db = new MySqlConnection(connection);
        await db.OpenAsync(ct);
        using var cmd = new MySqlCommand("""
            UPDATE demo_checkout SET pay_state='closed',revision=revision+1
            WHERE id=@id AND revision=@revision AND pay_state='unpaid' AND due_ticks<=@now
            """, db);
        cmd.Parameters.AddWithValue("@id", check.Id);
        cmd.Parameters.AddWithValue("@revision", check.Revision);
        cmd.Parameters.AddWithValue("@now", DateTimeOffset.UtcNow.UtcTicks);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }
}

/// <summary>预约只携带订单标识和业务版本，付款状态始终以业务库为准。</summary>
public sealed record PaymentCheck(string Id, int Revision);

/// <summary>由订单示例显式启用的关单处理器，普通 Worker 不需要连接业务库。</summary>
[JobOrbitIgnore]
public sealed class CloseUnpaid(OrderDemo orders) : IScheduledJob
{
    /// <inheritdoc/>
    public async ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        var changed = await orders.CloseAsync(context.GetPayload<PaymentCheck>(), cancellationToken);
        context.Journal.SetResultSummary(changed ? "未支付订单已关闭" : "业务状态已变化，保持原状");
    }
}
