using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>为数据维护页提供精确行数。与空间估算分开，避免将 InnoDB 估值和日志抽样当成实际数据量。</summary>
public sealed partial class MySqlSchedulerStore : IMaintenanceInventory
{
    /// <summary>用独立连接的一条一致性读取统计全部调度表，不占用调度线程的写连接。</summary>
    /// <param name="ct">请求取消时终止计数。</param>
    /// <returns>包括空表和迁移记录表的行数快照。</returns>
    public async Task<MaintenanceInventory> ReadInventoryAsync(CancellationToken ct)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        // 表名固定在迁移范围内，不接受客户端传入标识符。COUNT(*) 无需解析每条执行记录中的 JSON。
        using var command = new MySqlCommand("""
            SELECT 'es_executions', COUNT(*) FROM es_executions
            UNION ALL SELECT 'es_management', COUNT(*) FROM es_management
            UNION ALL SELECT 'es_jobs', COUNT(*) FROM es_jobs
            UNION ALL SELECT 'es_triggers', COUNT(*) FROM es_triggers
            UNION ALL SELECT 'es_workflows', COUNT(*) FROM es_workflows
            UNION ALL SELECT 'es_archive', COUNT(*) FROM es_archive
            UNION ALL SELECT 'es_operation_logs', COUNT(*) FROM es_operation_logs
            UNION ALL SELECT 'es_archive_clock', COUNT(*) FROM es_archive_clock
            UNION ALL SELECT 'es_retired_keys', COUNT(*) FROM es_retired_keys
            UNION ALL SELECT 'es_console', COUNT(*) FROM es_console
            UNION ALL SELECT 'es_owner', COUNT(*) FROM es_owner
            UNION ALL SELECT 'es_standby', COUNT(*) FROM es_standby
            UNION ALL SELECT 'es_commit_receipt', COUNT(*) FROM es_commit_receipt
            UNION ALL SELECT 'es_event_receipts', COUNT(*) FROM es_event_receipts
            UNION ALL SELECT 'es_key_expiry', COUNT(*) FROM es_key_expiry
            UNION ALL SELECT 'es_schema_history', COUNT(*) FROM es_schema_history
            """, connection);
        var sampledAt = DateTimeOffset.UtcNow;
        var tables = new List<MaintenanceTable>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            tables.Add(new(reader.GetString(0), reader.GetInt64(1)));
        return new(sampledAt, tables);
    }
}
