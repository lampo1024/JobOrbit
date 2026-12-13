using MySqlConnector;

namespace EventScheduler.Persistence.MySql;

/// <summary>数据库锁决定谁可以接管，递增令牌用于拒绝旧会话写入。心跳超时只告警，不强制抢锁。</summary>
public sealed partial class MySqlSchedulerStore
{
    /// <inheritdoc/>
    public int HeartbeatSeconds => schemaOptions?.HeartbeatSeconds ?? 0;
    /// <inheritdoc/>
    public SchedulerOwner? Owner { get; private set; }

    // 当前连接已获得数据库独占锁。先变更令牌再重载在途任务，避免恢复过程写入旧世代。
    private async Task ClaimAsync(MySqlSchemaOptions options, CancellationToken ct)
    {
        using var claim = new MySqlCommand("""
            INSERT INTO es_owner(slot,epoch,node_name,session_id,heartbeat_utc)
            VALUES(1,1,@name,CONNECTION_ID(),NULL)
            ON DUPLICATE KEY UPDATE epoch=epoch+1,node_name=@name,session_id=CONNECTION_ID(),heartbeat_utc=NULL
            """, Connection);
        claim.Parameters.AddWithValue("@name", options.NodeName);
        await claim.ExecuteNonQueryAsync(ct);
        using var read = new MySqlCommand("SELECT epoch FROM es_owner WHERE slot=1", Connection);
        Owner = new(options.NodeName, Convert.ToInt64(await read.ExecuteScalarAsync(ct)), null);
        // 只有成功接管后才移除本会话的备机身份，断连未完成接管的记录按心跳过期。
        using var cleanup = new MySqlCommand("""
            DELETE FROM es_standby WHERE session_id=CONNECTION_ID() OR heartbeat_utc < UTC_TIMESTAMP(6) - INTERVAL 1 DAY
            """, Connection);
        await cleanup.ExecuteNonQueryAsync(ct);
        if (HeartbeatSeconds > 0) await HeartbeatAsync(ct);
    }

    // 持有行锁直到事务提交，禁止在检查和写入之间切换所有权。
    private async Task VerifyOwnerAsync(MySqlTransaction tx, CancellationToken ct)
    {
        using var verify = new MySqlCommand("""
            SELECT epoch FROM es_owner WHERE slot=1 AND session_id=CONNECTION_ID()
            AND IS_USED_LOCK(CONCAT('es:', LEFT(SHA2(DATABASE(), 256), 60)))=CONNECTION_ID() FOR UPDATE
            """, Connection, tx);
        if (Owner == null || Convert.ToInt64(await verify.ExecuteScalarAsync(ct)) != Owner.Epoch)
            throw new InvalidOperationException("调度所有权已失效，拒绝写入。");
    }

    /// <inheritdoc/>
    public async Task HeartbeatAsync(CancellationToken ct)
    {
        await using var tx = await Connection.BeginTransactionAsync(ct);
        await VerifyOwnerAsync(tx, ct);
        using var cmd = new MySqlCommand("UPDATE es_owner SET heartbeat_utc=UTC_TIMESTAMP(6) WHERE slot=1", Connection, tx);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        Owner = Owner! with { HeartbeatUtc = DateTimeOffset.UtcNow };
    }
}
