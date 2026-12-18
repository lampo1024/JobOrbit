using System.Runtime.CompilerServices;
using System.Text.Json;
using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>复用原恢复索引。只有引擎显式支持按页恢复时才返回轻量预约，直接开库接口仍返回完整记录。</summary>
public sealed partial class MySqlSchedulerStore : IRecoveryPages
{
    private int _retiredKeyDays;
    int IRecoveryPages.RetiredKeyDays { set => _retiredKeyDays = value; }
    private volatile string? _storageState;
    string? IRecoveryPages.StorageState => _storageState;
    bool IRecoveryPages.CompactReservations => schemaOptions?.RecoveryPageSize > 0;

    /// <inheritdoc/>
    async IAsyncEnumerable<IReadOnlyList<ExecutionRecord>> IRecoveryPages.ReadRecoveryAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
        var policy = schemaOptions!;
        long ticks = -1;
        var id = "";
        long bytes = 0;
        while (true)
        {
            // 现有 ix_es_recovery 覆盖游标。精确到 ticks，同一时间的多笔预约由主键继续分页。
            // JSON_REMOVE 在服务器端去掉可能很大的密文或业务输入，保留分组、请求键和到期时间。
            using var command = new MySqlCommand("""
                SELECT CASE WHEN document->>'$.Status' = '8'
                    THEN JSON_REMOVE(document,'$.Snapshot.PayloadJson') ELSE document END,
                    created_ticks,id
                FROM es_executions WHERE is_terminal=0
                    AND (created_ticks>@ticks OR (created_ticks=@ticks AND id>@id))
                ORDER BY created_ticks,id LIMIT @size
                """, Connection) { CommandTimeout = policy.CommandTimeoutSeconds };
            command.Parameters.AddWithValue("@ticks", ticks);
            command.Parameters.AddWithValue("@id", id);
            command.Parameters.AddWithValue("@size", policy.RecoveryPageSize);
            var page = new List<ExecutionRecord>(policy.RecoveryPageSize);
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var data = reader.GetString(0);
                    // 逐行累计实际字符串大小，超过配置上限直接拒绝启动，禁止在部分恢复后派发。
                    bytes += data.Length * 2L;
                    if (policy.RecoveryBytesLimit > 0 && bytes > policy.RecoveryBytesLimit)
                        throw new SchedulerValidationException("恢复数据超过 RecoveryBytesLimit，已保留全部记录。");
                    var row = JsonSerializer.Deserialize<ExecutionRecord>(data, Json);
                    if (row == null || row.IsTerminal) throw new InvalidOperationException("恢复记录无效。");
                    page.Add(row);
                    ticks = reader.GetInt64(1);
                    id = reader.GetString(2);
                }
            }
            if (page.Count > 0) yield return page;
            if (page.Count < policy.RecoveryPageSize) yield break;
        }
    }
}
