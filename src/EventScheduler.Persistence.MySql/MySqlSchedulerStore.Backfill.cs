using System.Text.Json;
using MySqlConnector;

namespace EventScheduler.Persistence.MySql;

/// <summary>按幂等键前缀识别新旧补跑数据。先按可见记录选取批次，再提取当前页的摘要。</summary>
public sealed partial class MySqlSchedulerStore : IBackfillHistory
{
    /// <inheritdoc/>
    public async Task<BackfillPage> ReadBackfillsAsync(ExecutionQuery scope, string? before, CancellationToken ct)
    {
        await using var db = new MySqlConnection(connectionString);
        await db.OpenAsync(ct);
        using var cmd = db.CreateCommand();
        // 可见性由固定 SQL 和绑定的授权列表生成，先过滤再分组，避免暴露其他组的批次数。
        var visible = BindVisibility(cmd, scope) ?? "1=1";
        cmd.CommandText = $"""
            WITH visible AS (
                SELECT id,job_id,RIGHT(fire_key,32) AS request_id,created_ticks
                FROM es_executions WHERE fire_key LIKE 'backfill:%' AND {visible}
            ), batches AS (
                SELECT job_id,request_id,MIN(CONCAT(LPAD(created_ticks,19,'0'),id)) AS sort_key
                FROM visible GROUP BY job_id,request_id
                HAVING @before IS NULL OR sort_key < @before
                ORDER BY sort_key DESC LIMIT @size
            )
            SELECT b.sort_key,JSON_REMOVE(e.document,'$.Attempts','$.Snapshot.PayloadJson','$.LiveReport','$.Error','$.Review')
            FROM batches b JOIN visible v USING (job_id,request_id)
            JOIN es_executions e ON e.id=v.id
            ORDER BY b.sort_key DESC
            """;
        cmd.Parameters.AddWithValue("@before", (object?)before ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@size", BackfillPage.PageSize + 1);
        var items = new List<BackfillItem>();
        string? key = null;
        var count = 0;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var current = reader.GetString(0);
            if (key != current && ++count > BackfillPage.PageSize) return new([.. items], key);
            key = current;
            if (BackfillItem.From(JsonSerializer.Deserialize<ExecutionRecord>(reader.GetString(1), Json)!) is { } item)
                items.Add(item);
        }
        return new([.. items], null);
    }
}
