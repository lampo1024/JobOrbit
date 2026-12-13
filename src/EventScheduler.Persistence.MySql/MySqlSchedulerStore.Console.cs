using MySqlConnector;

namespace EventScheduler.Persistence.MySql;

/// <summary>管理控制台与调度器共用持锁连接写入，后台查询使用独立连接。</summary>
public sealed partial class MySqlSchedulerStore : IConsoleStore, INodeDirectory
{
    /// <inheritdoc/>
    public async Task<SchedulerNode[]> ReadNodesAsync(CancellationToken ct)
    {
        await using var db = new MySqlConnection(connectionString);
        await db.OpenAsync(ct);
        // 主节点用锁会话确认所有权，等待节点连续五个两秒周期未续报则显示超时。
        // 过期的备机保留一天便于排查。只看时间不触发接管。
        using var cmd = new MySqlCommand("""
            SELECT session_id,node_name,epoch,NULL AS started_utc,heartbeat_utc,
                CASE WHEN NOT (IS_USED_LOCK(CONCAT('es:',LEFT(SHA2(DATABASE(),256),60))) <=> session_id) THEN 'Offline'
                     WHEN heartbeat_utc IS NULL THEN 'NoHeartbeat'
                     WHEN TIMESTAMPDIFF(SECOND,heartbeat_utc,UTC_TIMESTAMP(6)) >= @timeout THEN 'Stale'
                     ELSE 'Healthy' END AS health
            FROM es_owner WHERE slot=1
            UNION ALL
            SELECT session_id,node_name,NULL,started_utc,heartbeat_utc,
                IF(TIMESTAMPDIFF(SECOND,heartbeat_utc,UTC_TIMESTAMP(6)) >= 10,'Stale','Waiting')
            FROM es_standby WHERE heartbeat_utc >= UTC_TIMESTAMP(6) - INTERVAL 1 DAY
                AND session_id NOT IN (SELECT session_id FROM es_owner WHERE slot=1)
            """, db) { CommandTimeout = 5 };
        cmd.Parameters.AddWithValue("@timeout", Math.Max(10, HeartbeatSeconds * 3));
        var result = new List<SchedulerNode>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        DateTimeOffset? Utc(int col) => reader.IsDBNull(col) ? null :
            new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(col), DateTimeKind.Utc));
        while (await reader.ReadAsync(ct))
        {
            var primary = !reader.IsDBNull(2);
            result.Add(new(reader.GetUInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                reader.GetString(1), primary ? "Primary" : "Standby", reader.GetString(5),
                primary ? reader.GetInt64(2) : null, Utc(3), Utc(4)));
        }
        return result.ToArray();
    }
}
