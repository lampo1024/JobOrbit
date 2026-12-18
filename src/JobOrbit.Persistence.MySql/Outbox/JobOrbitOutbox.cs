using System.Data;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>独立于调度库的事务发件箱。业务写入使用调用方事务，后台领取仅在短事务内持锁。</summary>
/// <typeparam name="TJob">处理该主题的已注册任务。</typeparam>
public sealed class JobOrbitOutbox<TJob> : BackgroundService, IOutboxDirectory where TJob : class, IScheduledJob
{
    private readonly string _connection;
    private readonly string _jobKey;
    /// <inheritdoc/>
    public string JobKey => _jobKey;
    private readonly IScheduler _scheduler;
    private readonly ILogger<JobOrbitOutbox<TJob>> _log;
    private readonly Func<BusinessReference, CancellationToken, Task<bool>>? _required;

    /// <summary>为一个稳定任务标识构造投递器。同一业务库可有多个竞争消费者。</summary>
    /// <param name="connection">业务库连接字符串。</param><param name="jobKey">目标任务标识。</param>
    /// <param name="scheduler">调度接口。</param><param name="log">宿主日志。</param>
    /// <param name="required">按业务当前状态判断是否仍需检查，返回假时尝试撤销。</param>
    public JobOrbitOutbox(string connection, string jobKey, IScheduler scheduler, ILogger<JobOrbitOutbox<TJob>> log,
        Func<BusinessReference, CancellationToken, Task<bool>>? required = null)
    {
        MySqlSession.ValidateConnectionString(connection);
        TriggerCalculator.ValidateKey(jobKey, "JobKey");
        (_connection, _jobKey, _scheduler, _log, _required) = (connection, jobKey, scheduler, log, required);
    }

    /// <summary>部署时单独建表，绝不在提交订单的事务中执行会隐式提交的 DDL。</summary>
    /// <param name="ct">取消迁移。</param><returns>建表结果。</returns>
    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        using var cmd = new MySqlCommand("""
            CREATE TABLE IF NOT EXISTS joborbit_outbox (
              job_key VARCHAR(128) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
              request_id CHAR(32) CHARACTER SET ascii NOT NULL,
              kind VARCHAR(32) NOT NULL,business_key VARCHAR(64) NOT NULL,due_ticks BIGINT NOT NULL,
              payload JSON NOT NULL,execution_id CHAR(32) CHARACTER SET ascii NULL,
              state VARCHAR(16) NOT NULL,attempts INT NOT NULL DEFAULT 0,issue VARCHAR(64) NULL,
              check_at DATETIME(6) NULL,lease CHAR(32) CHARACTER SET ascii NULL,
              PRIMARY KEY(job_key,request_id),KEY ix_delivery(job_key,check_at,request_id),
              KEY ix_business(job_key,business_key,due_ticks DESC,request_id),
              KEY ix_review(job_key,state,due_ticks,request_id)
            ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_bin
            """, db);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>与订单共用事务保存原始期限和稳定请求 ID。建议参数仅含业务主键及版本。</summary>
    /// <param name="tx">尚未提交的业务事务。</param><param name="id">不可复用的投递标识。</param>
    /// <param name="business">非敏感业务标识。</param><param name="due">原始截止时间。</param>
    /// <param name="payload">仅供该业务处理器使用的输入。</param><param name="ct">调用方取消令牌。</param>
    /// <returns>写入结果，提交或回滚由调用方决定。</returns>
    public async Task EnqueueAsync(MySqlTransaction tx, Guid id, BusinessReference business, DateTimeOffset due,
        object payload, CancellationToken ct = default)
    {
        if (tx.Connection == null || tx.Connection.Database != new MySqlConnectionStringBuilder(_connection).Database)
            throw new ArgumentException("请在已配置的业务库事务中写入待投消息。");
        if (id == Guid.Empty || due.UtcDateTime.Year is < 2000 or > 9980 || business == null ||
            string.IsNullOrWhiteSpace(business.Kind) || business.Kind.Length > 32 || business.Kind.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(business.Key) || business.Key.Length > 64 || business.Key.Any(char.IsControl))
            throw new ArgumentException("请检查业务标识、请求标识与截止时间。");
        var json = JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);
        TriggerCalculator.ValidateJson(json);
        using var cmd = new MySqlCommand("""
            INSERT INTO joborbit_outbox(job_key,request_id,kind,business_key,due_ticks,payload,state,check_at)
            VALUES(@job,@id,@kind,@key,@due,@payload,'Pending',UTC_TIMESTAMP(6))
            """, tx.Connection, tx);
        Bind(cmd, id);
        cmd.Parameters.AddWithValue("@kind", business.Kind);
        cmd.Parameters.AddWithValue("@key", business.Key);
        cmd.Parameters.AddWithValue("@due", due.UtcTicks);
        cmd.Parameters.AddWithValue("@payload", json);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>按业务标识列出最近的投递结果，限制单次响应大小，不返回业务参数。</summary>
    /// <param name="businessKey">完整业务标识。为空时只查待核对条目。</param><param name="ct">调用方取消令牌。</param>
    /// <returns>最近一百条回执。</returns>
    public async Task<IReadOnlyList<DeliveryReceipt>> FindAsync(string? businessKey, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        const string columns = "SELECT request_id,kind,business_key,due_ticks,execution_id,state,attempts,issue,check_at " +
            "FROM joborbit_outbox WHERE job_key=@job AND ";
        // 拆分两个固定查询，均可按对应联合索引取前一百条，避免在大表上使用 OR 扫描。
        var review = string.IsNullOrWhiteSpace(businessKey);
        using var cmd = new MySqlCommand(columns + (review
            ? "state='Review' ORDER BY due_ticks,request_id LIMIT 100"
            : "business_key=@key ORDER BY due_ticks DESC,request_id LIMIT 100"), db) { CommandTimeout = 5 };
        cmd.Parameters.AddWithValue("@job", _jobKey);
        if (!review) cmd.Parameters.AddWithValue("@key", businessKey);
        var rows = new List<DeliveryReceipt>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) rows.Add(Read(reader));
        return rows;
    }

    /// <summary>解除人工挂起。已经受理的执行只重新核对，绝不自动重放失败的业务操作。</summary>
    /// <param name="id">原消息标识。</param><param name="ct">取消令牌。</param><returns>是否受理。</returns>
    public async Task<bool> RetryAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct);
        using var cmd = new MySqlCommand("""
            UPDATE joborbit_outbox SET check_at=UTC_TIMESTAMP(6),state='Pending',attempts=0,issue=NULL
            WHERE job_key=@job AND request_id=@id AND state='Review'
            """, db);
        Bind(cmd, id);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    /// <summary>收到业务提交信号后也可主动调用。一次最多处理十六条，跨进程使用短租约竞争。</summary>
    /// <param name="ct">停止领取新消息。</param><returns>已核对数量。</returns>
    public async Task<int> DeliverBatchAsync(CancellationToken ct = default)
    {
        for (var i = 0; i < 16; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var lease = Guid.NewGuid().ToString("N");
            var item = await ClaimAsync(lease, timeout.Token);
            if (item == null) return i;
            var (row, payload) = item.Value;
            var execution = row.ExecutionId;
            string state = "Review";
            string? issue = null;
            DateTimeOffset? next = null;
            var attempts = row.Attempts + 1;
            try
            {
                var needed = _required == null || await _required(row.Business, timeout.Token);
                // 付款可能发生在预约提交成功与写回回执之间。先找回原 ID，再按业务身份校验并撤销。
                if (!needed && execution == null && _scheduler is SchedulerEngine engine)
                    execution = await engine.ResolveBusinessAsync(_jobKey, row.RequestId, timeout.Token);
                if (needed && execution == null)
                {
                    using var data = JsonDocument.Parse(payload);
                    execution = await _scheduler.ScheduleBusinessAsync<TJob>(row.Business, row.DueAtUtc, data.RootElement,
                        row.RequestId, _jobKey, timeout.Token);
                    if (_required != null) needed = await _required(row.Business, timeout.Token);
                }
                if (execution == null) state = "Cancelled";
                else
                {
                    var record = await _scheduler.GetExecutionAsync(execution.Value, timeout.Token);
                    if (record == null) issue = "missing_execution";
                    else if (record.Business != row.Business) issue = "identity_conflict";
                    else if (record.IsTerminal)
                    {
                        if (record.Status is ExecutionStatus.Succeeded or ExecutionStatus.Cancelled)
                            state = record.Status.ToString();
                        else issue = record.Status.ToString();
                    }
                    else if (!needed && record.Status == ExecutionStatus.Delayed)
                    {
                        await _scheduler.ChangeReservationAsync(record.Id,
                            new(row.RequestId, record.Version, null, "业务已完成"), timeout.Token);
                        state = "Cancelled";
                    }
                    else
                    {
                        state = "Scheduled";
                        next = record.ScheduledAtUtc.AddMinutes(1);
                        if (next < DateTimeOffset.UtcNow)
                        {
                            if (attempts >= 8) { state = "Review"; issue = "overdue"; next = null; }
                            else next = DateTimeOffset.UtcNow.AddMinutes(1);
                        }
                    }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                issue = (ex as SchedulerValidationException)?.Code ?? ex.GetType().Name;
                if (attempts < 8)
                {
                    state = "Pending";
                    next = DateTimeOffset.UtcNow.AddSeconds(Math.Min(300, 1 << attempts) + Random.Shared.NextDouble());
                }
            }
            // 完成回执也须核对租约，旧进程不能覆盖新投递者的处理结果。
            await using var db = await OpenAsync(ct);
            using var save = new MySqlCommand("""
                UPDATE joborbit_outbox SET execution_id=@execution,state=@state,issue=@issue,
                    attempts=@attempts,check_at=@next,lease=NULL
                WHERE job_key=@job AND request_id=@id AND lease=@lease
                """, db) { CommandTimeout = 5 };
            Bind(save, row.RequestId);
            save.Parameters.AddWithValue("@execution", execution?.ToString("N"));
            save.Parameters.AddWithValue("@state", state);
            save.Parameters.AddWithValue("@issue", issue);
            save.Parameters.AddWithValue("@attempts", attempts);
            save.Parameters.AddWithValue("@next", next?.UtcDateTime);
            save.Parameters.AddWithValue("@lease", lease);
            await save.ExecuteNonQueryAsync(ct);
        }
        return 16;
    }

    /// <summary>低频空闲等待与故障退避避免压垮业务数据库，任何投递故障均限制在组件内。</summary>
    /// <param name="stoppingToken">宿主停机令牌。</param><returns>服务生命周期。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = 2000;
            try
            {
                // 备机和恢复中的引擎无法接单，不能抢占业务租约或耗尽人工核对前的重试预算。
                if ((_scheduler is not SchedulerEngine engine || engine.ReadHealth().State == "Ready") &&
                    await DeliverBatchAsync(stoppingToken) == 16) delay = 250;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                _log.LogWarning("业务投递暂停，等待重试。原因 {Failure}", ex.GetType().Name);
                delay = 15000;
            }
            try { await Task.Delay(delay, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }

    private async Task<(DeliveryReceipt Row, string Json)?> ClaimAsync(string lease, CancellationToken ct)
    {
        await using var db = await OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        using var claim = new MySqlCommand("""
            SELECT request_id,kind,business_key,due_ticks,execution_id,state,attempts,issue,check_at,payload
            FROM joborbit_outbox WHERE job_key=@job AND check_at<=UTC_TIMESTAMP(6)
            ORDER BY check_at,request_id LIMIT 1 FOR UPDATE SKIP LOCKED
            """, db, tx);
        claim.Parameters.AddWithValue("@job", _jobKey);
        DeliveryReceipt row;
        string json;
        await using (var reader = await claim.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return null;
            row = Read(reader);
            json = reader.GetString(9);
        }
        using var mark = new MySqlCommand("""
            UPDATE joborbit_outbox SET lease=@lease,check_at=UTC_TIMESTAMP(6)+INTERVAL 60 SECOND
            WHERE job_key=@job AND request_id=@id
            """, db, tx);
        Bind(mark, row.RequestId);
        mark.Parameters.AddWithValue("@lease", lease);
        await mark.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return (row, json);
    }

    private static DeliveryReceipt Read(MySqlDataReader r) => new(Guid.Parse(r.GetString(0)),
        new(r.GetString(1), r.GetString(2)), new(r.GetInt64(3), TimeSpan.Zero),
        r.IsDBNull(4) ? null : Guid.Parse(r.GetString(4)), r.GetString(5), r.GetInt32(6),
        r.IsDBNull(7) ? null : r.GetString(7),
        r.IsDBNull(8) ? null : new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(8), DateTimeKind.Utc)));

    private void Bind(MySqlCommand cmd, Guid id)
    {
        cmd.Parameters.AddWithValue("@job", _jobKey);
        cmd.Parameters.AddWithValue("@id", id.ToString("N"));
    }

    private async Task<MySqlConnection> OpenAsync(CancellationToken ct)
    {
        var db = new MySqlConnection(_connection);
        try { await db.OpenAsync(ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
}

/// <summary>仅显式注册时启动业务投递服务，保持默认宿主无额外后台负担。</summary>
public static class OutboxRegistration
{
    /// <summary>注册业务投递器，不自动修改业务库结构。</summary>
    /// <typeparam name="TJob">已注册处理器。</typeparam><param name="builder">JobOrbit 构建器。</param>
    /// <param name="connection">业务库连接。</param><param name="jobKey">稳定任务标识。</param>
    /// <param name="required">是否仍需执行。</param><returns>原构建器。</returns>
    /// <param name="exposeToDashboard">显式启用管理端对账和受限重试，默认只允许宿主代码访问。</param>
    public static SchedulerBuilder AddOutbox<TJob>(this SchedulerBuilder builder, string connection, string jobKey,
        Func<BusinessReference, CancellationToken, Task<bool>>? required = null, bool exposeToDashboard = false)
        where TJob : class, IScheduledJob
    {
        if (builder.Services.Any(d => d.ServiceType == typeof(JobOrbitOutbox<TJob>)))
            throw new ArgumentException("同一处理器只能注册一个业务发件箱。");
        builder.Services.AddSingleton(sp =>
        {
            // 内存调度器重启后会丢失已确认的预约，不能作为持久发件箱的接收端。
            if (sp.GetRequiredService<ISchedulerStore>() is MemorySchedulerStore)
                throw new InvalidOperationException("业务发件箱要求宿主启用持久化调度存储。");
            return new JobOrbitOutbox<TJob>(connection, jobKey, sp.GetRequiredService<IScheduler>(),
                sp.GetRequiredService<ILogger<JobOrbitOutbox<TJob>>>(), required);
        });
        if (exposeToDashboard)
            builder.Services.AddSingleton<IOutboxDirectory>(sp => sp.GetRequiredService<JobOrbitOutbox<TJob>>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<JobOrbitOutbox<TJob>>());
        return builder;
    }
}
