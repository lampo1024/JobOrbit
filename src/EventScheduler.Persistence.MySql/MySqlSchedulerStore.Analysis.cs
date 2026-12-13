using System.Globalization;
using System.Text.Json;
using MySqlConnector;

namespace EventScheduler.Persistence.MySql;

/// <summary>概览分析只投影时间、分类和主键。用户进入排名明细时再按当前页主键读取完整执行。</summary>
public sealed partial class MySqlSchedulerStore : IExecutionAnalysisStore
{
    /// <inheritdoc/>
    public async Task<ExecutionFact[]> ReadFactsAsync(ExecutionQuery scope, DateTimeOffset from, DateTimeOffset through, CancellationToken ct)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var cmd = connection.CreateCommand();
        var filters = HistoryFilters(scope, cmd);
        // 不能用创建时间下界，跨天运行的任务也要计入结束窗口。UTC 秒先粗筛，七位小数在读取时精确比较。
        filters.Add("is_terminal=1 AND LEFT(document->>'$.CompletedAtUtc',19) BETWEEN @since AND @through");
        cmd.Parameters.AddWithValue("@since", from.UtcDateTime.ToString("s", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@through", through.UtcDateTime.ToString("s", CultureInfo.InvariantCulture));
        cmd.CommandText = """
            SELECT id,job_id,document->>'$.CompletedAtUtc',document->>'$.Status',
              document->>'$.Attempts[last].Outcome',document->>'$.Attempts[last].FailureKind',
              document->'$.Attempts[*].StartedAtUtc',document->'$.Attempts[*].FinishedAtUtc',
              document->>'$.StartedAtUtc'
            FROM es_executions WHERE
            """ + " " + string.Join(" AND ", filters);
        var facts = new List<ExecutionFact>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var end = DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture);
            if (end <= from || end > through) continue;
            var status = (ExecutionStatus)int.Parse(reader.GetString(3), CultureInfo.InvariantCulture);
            var outcome = reader.IsDBNull(4) ? null : (AttemptOutcome?)int.Parse(reader.GetString(4), CultureInfo.InvariantCulture);
            var cause = ExecutionFact.Failure(status, outcome, reader.IsDBNull(5) ? null : reader.GetString(5));
            long? work = null;
            long retry = 0;
            if (!reader.IsDBNull(6) && !reader.IsDBNull(7))
            {
                var starts = JsonSerializer.Deserialize<DateTimeOffset[]>(reader.GetString(6))!;
                var finishes = JsonSerializer.Deserialize<DateTimeOffset[]>(reader.GetString(7))!;
                for (var i = 0; i < Math.Min(starts.Length, finishes.Length); i++)
                {
                    var attemptMs = Math.Max(0, (finishes[i] - starts[i]).Ticks / TimeSpan.TicksPerMillisecond);
                    work = (work ?? 0) + attemptMs;
                    if (i > 0) retry += attemptMs;
                }
            }
            long? duration = !reader.IsDBNull(8) && DateTimeOffset.TryParse(reader.GetString(8), CultureInfo.InvariantCulture, out var start)
                ? Math.Max(0, (end - start).Ticks / TimeSpan.TicksPerMillisecond) : null;
            facts.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), end, work ?? duration, retry, cause, duration));
        }
        return facts.ToArray();
    }

    /// <inheritdoc/>
    public async Task<ExecutionPage> RankedPageAsync(ExecutionQuery scope, Guid[] ids, CancellationToken ct)
    {
        var page = ExecutionPage.Clamp(scope, ids.Length);
        var keys = ids.Skip((page - 1) * scope.PageSize).Take(scope.PageSize).ToArray();
        if (keys.Length == 0) return new([], ids.Length, page, scope.PageSize);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var cmd = connection.CreateCommand();
        var filters = HistoryFilters(scope, cmd);
        // 占位符只用服务端页内序号，主键仍由数据库驱动绑定。
        var names = new string[keys.Length];
        for (var i = 0; i < keys.Length; i++)
        {
            names[i] = "@row" + i;
            cmd.Parameters.AddWithValue(names[i], keys[i].ToString("N"));
        }
        filters.Add("id IN (" + string.Join(",", names) + ")");
        cmd.CommandText = "SELECT " + HistoryDocument(scope) + " FROM es_executions WHERE " + string.Join(" AND ", filters);
        var rows = new Dictionary<Guid, ExecutionRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = JsonSerializer.Deserialize<ExecutionRecord>(reader.GetString(0), Json)!;
            rows[row.Id] = row;
        }
        return new(keys.Where(rows.ContainsKey).Select(id => rows[id]).ToArray(), ids.Length, page, scope.PageSize);
    }
}
