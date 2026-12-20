using System.Text.Json;
using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>变更记录与配置同事务写入。读取使用独立连接，避免阻塞调度器写入。</summary>
public sealed partial class MySqlSchedulerStore : IManagementHistory
{
    private async Task InsertManagementAsync(ManagementEntry row, MySqlTransaction tx, CancellationToken ct)
    {
        using var cmd = new MySqlCommand(row.Operation == null ? """
            INSERT INTO es_management(entry_id,at_ticks,actor,action_name,target,success,reason,object_version,protected_config,client_info)
            VALUES(@id,@at,@actor,@action,@target,@success,@reason,@version,@config,@client)
            """ : """
            INSERT INTO es_operation_logs(entry_id,at_ticks,actor,action_name,run_id,success,reason,details)
            VALUES(@id,@at,@actor,@action,@target,@success,@reason,@details)
            """, Connection, tx);
        if (row.Operation != null) cmd.Parameters.AddWithValue("@details", JsonSerializer.Serialize(row.Operation));
        else cmd.Parameters.AddWithValue("@client", row.Client == null ? null : JsonSerializer.Serialize(row.Client));
        cmd.Parameters.AddWithValue("@id", row.Id.ToString("N"));
        cmd.Parameters.AddWithValue("@at", row.AtUtc.UtcTicks);
        cmd.Parameters.AddWithValue("@actor", row.Actor);
        cmd.Parameters.AddWithValue("@action", row.Action);
        cmd.Parameters.AddWithValue("@target", row.Target?.ToString("N"));
        cmd.Parameters.AddWithValue("@success", row.Success);
        cmd.Parameters.AddWithValue("@reason", row.Reason);
        cmd.Parameters.AddWithValue("@version", row.Version);
        cmd.Parameters.AddWithValue("@config", row.ProtectedConfig);
        try { await cmd.ExecuteNonQueryAsync(ct); }
        catch (MySqlException ex) when (row.Operation != null && !ct.IsCancellationRequested &&
            Connection.State == System.Data.ConnectionState.Open && !Recoverable(ex))
        {
            // 运维表权限缺失时让本次维护回滚，保留主调度的所有权错误与断线恢复路径。
            throw new SchedulerValidationException($"无法写入操作日志，请检查 es_operation_logs 权限和结构（MySQL {ex.Number}）。");
        }
    }

    /// <inheritdoc/>
    public async Task<ManagementEntry[]> ReadManagementAsync(ManagementFilter filter, CancellationToken ct)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var cmd = connection.CreateCommand();
        const string audit = """
            SELECT entry_id,at_ticks,actor,action_name,target,success,reason,object_version,
                   IF(@revisions,protected_config,NULL),
                   EXISTS(SELECT 1 FROM es_management a WHERE a.target=m.entry_id AND a.action_name='告警确认' AND a.success=1) AS acknowledged,
                   client_info
            FROM es_management m WHERE (@target IS NULL OR target=@target)
            AND (@id IS NULL OR entry_id=@id) AND (@actor IS NULL OR actor=@actor)
            AND (@action IS NULL OR action_name=@action) AND (@start IS NULL OR at_ticks>=@start)
            AND (@end IS NULL OR at_ticks<@end) AND (@revisions=0 OR protected_config IS NOT NULL)
            AND (@before IS NULL OR object_version < @before)
            AND (@keyword IS NULL OR LOCATE(@keyword,reason)>0)
            HAVING @ack IS NULL OR acknowledged=@ack
            ORDER BY sequence_id DESC LIMIT 100
            """;
        const string operations = """
            SELECT entry_id,at_ticks,actor,action_name,run_id,success,reason,details
            FROM es_operation_logs WHERE (@target IS NULL OR run_id=@target)
            AND (@id IS NULL OR entry_id=@id) AND (@actor IS NULL OR actor=@actor)
            AND (@action IS NULL OR action_name=@action) AND (@start IS NULL OR at_ticks>=@start)
            AND (@end IS NULL OR at_ticks<@end) AND (@keyword IS NULL OR LOCATE(@keyword,reason)>0)
            ORDER BY sequence_id DESC LIMIT 100
            """;
        // 每个来源单独使用索引截断到 100 条。仅汇总视图合并两页，配置回滚不会访问操作日志。
        var includeOperations = !filter.Revisions && filter.BeforeVersion == null && filter.Acknowledged != true &&
            (filter.OperationsOnly || filter.Action is null or "" or "数据归档" or "数据清理");
        if (filter.OperationsOnly && !includeOperations) return [];
        cmd.CommandText = filter.OperationsOnly ? operations : includeOperations ? audit + ";" + operations : audit;
        cmd.Parameters.AddWithValue("@keyword", string.IsNullOrWhiteSpace(filter.ReasonContains) ? null : filter.ReasonContains);
        cmd.Parameters.AddWithValue("@before", filter.BeforeVersion);
        cmd.Parameters.AddWithValue("@ack", filter.Acknowledged);
        cmd.Parameters.AddWithValue("@target", filter.Target?.ToString("N"));
        cmd.Parameters.AddWithValue("@id", filter.EntryId?.ToString("N"));
        cmd.Parameters.AddWithValue("@actor", string.IsNullOrEmpty(filter.Actor) ? null : filter.Actor);
        cmd.Parameters.AddWithValue("@action", string.IsNullOrEmpty(filter.Action) ? null : filter.Action);
        cmd.Parameters.AddWithValue("@start", filter.FromUtc?.UtcTicks);
        cmd.Parameters.AddWithValue("@end", filter.ToUtc?.UtcTicks);
        cmd.Parameters.AddWithValue("@revisions", filter.Revisions);
        var rows = new List<ManagementEntry>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var operation = filter.OperationsOnly;
        do
        {
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new(Guid.Parse(reader.GetString(0)), new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero),
                    reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)),
                    reader.GetBoolean(5), reader.IsDBNull(6) ? null : reader.GetString(6),
                    operation || reader.IsDBNull(7) ? null : reader.GetInt64(7),
                    operation || reader.IsDBNull(8) ? null : reader.GetString(8), !operation && reader.GetBoolean(9))
                {
                    Operation = operation ? JsonSerializer.Deserialize<OperationDetails>(reader.GetString(7)) : null,
                    Client = operation || reader.IsDBNull(10) ? null : JsonSerializer.Deserialize<AuditClient>(reader.GetString(10))
                });
            }
            operation = true;
        } while (await reader.NextResultAsync(ct));
        return includeOperations ? rows.OrderByDescending(x => x.AtUtc).Take(100).ToArray() : rows.ToArray();
    }
}
