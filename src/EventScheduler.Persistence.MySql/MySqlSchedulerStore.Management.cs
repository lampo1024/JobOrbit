using MySqlConnector;

namespace EventScheduler.Persistence.MySql;

/// <summary>变更记录与配置同事务写入。读取使用独立连接，避免阻塞调度器写入。</summary>
public sealed partial class MySqlSchedulerStore : IManagementHistory
{
    private async Task InsertManagementAsync(ManagementEntry row, MySqlTransaction tx, CancellationToken ct)
    {
        using var cmd = new MySqlCommand("""
            INSERT INTO es_management(entry_id,at_ticks,actor,action_name,target,success,reason,object_version,protected_config)
            VALUES(@id,@at,@actor,@action,@target,@success,@reason,@version,@config)
            """, Connection, tx);
        cmd.Parameters.AddWithValue("@id", row.Id.ToString("N"));
        cmd.Parameters.AddWithValue("@at", row.AtUtc.UtcTicks);
        cmd.Parameters.AddWithValue("@actor", row.Actor);
        cmd.Parameters.AddWithValue("@action", row.Action);
        cmd.Parameters.AddWithValue("@target", row.Target?.ToString("N"));
        cmd.Parameters.AddWithValue("@success", row.Success);
        cmd.Parameters.AddWithValue("@reason", row.Reason);
        cmd.Parameters.AddWithValue("@version", row.Version);
        cmd.Parameters.AddWithValue("@config", row.ProtectedConfig);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <inheritdoc/>
    public async Task<ManagementEntry[]> ReadManagementAsync(ManagementFilter filter, CancellationToken ct)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT entry_id,at_ticks,actor,action_name,target,success,reason,object_version,
                   IF(@revisions,protected_config,NULL),
                   EXISTS(SELECT 1 FROM es_management a WHERE a.target=m.entry_id AND a.action_name='告警确认' AND a.success=1) AS acknowledged
            FROM es_management m WHERE (@target IS NULL OR target=@target)
            AND (@id IS NULL OR entry_id=@id) AND (@actor IS NULL OR actor=@actor)
            AND (@action IS NULL OR action_name=@action) AND (@start IS NULL OR at_ticks>=@start)
            AND (@end IS NULL OR at_ticks<@end) AND (@revisions=0 OR protected_config IS NOT NULL)
            AND (@before IS NULL OR object_version < @before)
            AND (@keyword IS NULL OR LOCATE(@keyword,reason)>0)
            HAVING @ack IS NULL OR acknowledged=@ack
            ORDER BY sequence_id DESC LIMIT 100
            """;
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
        while (await reader.ReadAsync(ct))
            rows.Add(new(Guid.Parse(reader.GetString(0)), new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero),
                reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : Guid.Parse(reader.GetString(4)),
                reader.GetBoolean(5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetInt64(7),
                reader.IsDBNull(8) ? null : reader.GetString(8), reader.GetBoolean(9)));
        return rows.ToArray();
    }
}
