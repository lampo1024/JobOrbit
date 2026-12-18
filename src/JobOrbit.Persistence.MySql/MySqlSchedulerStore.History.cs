using System.Data;
using System.Globalization;
using System.Text.Json;
using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>在数据库内筛选、计数和分页，清理时先保存去重键再删除同一批明细。</summary>
public sealed partial class MySqlSchedulerStore : IExecutionHistoryStore, IExecutionVolumeStore, IJobStatisticsStore, IAlertMaintenance
{
    /// <inheritdoc/>
    public async Task<StorageFootprint[]> SpaceAsync(CancellationToken ct)
    {
        await using var c = new MySqlConnection(connectionString);
        await c.OpenAsync(ct);
        using var cmd = new MySqlCommand("""
          SELECT TABLE_NAME,TABLE_ROWS,DATA_LENGTH,INDEX_LENGTH FROM information_schema.TABLES
          WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME IN ('es_jobs','es_triggers','es_executions','es_retired_keys','es_management','es_operation_logs','es_archive','es_archive_clock','es_workflows','es_owner','es_console','es_standby','es_commit_receipt','es_event_receipts','es_key_expiry')
          ORDER BY DATA_LENGTH DESC
          """, c);
        var list = new List<StorageFootprint>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) list.Add(new(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)));
        await reader.DisposeAsync();
        // 只读取最新一千条 JSON，避免打开运维抽屉时扫描整张执行表。逻辑字节不再叠加进物理表空间。
        using var sample = new MySqlCommand("""
            SELECT COUNT(*),COALESCE(SUM(OCTET_LENGTH(JSON_EXTRACT(document,'$.Attempts[*].Report.Logs'))),0)
            FROM (SELECT document FROM es_executions ORDER BY created_ticks DESC,id DESC LIMIT 1000) recent
            """, c);
        await using var logs = await sample.ExecuteReaderAsync(ct);
        if (await logs.ReadAsync(ct)) list.Add(new("execution_logs_sample", logs.GetInt64(0), logs.GetInt64(1), 0));
        return list.ToArray();
    }
    /// <inheritdoc/>
    public async Task<ExecutionRecord?> ArchivedAsync(Guid id, CancellationToken ct)
    {
        await using var c = new MySqlConnection(connectionString);
        await c.OpenAsync(ct);
        using var cmd = new MySqlCommand("SELECT document FROM es_archive WHERE id=@id", c);
        cmd.Parameters.AddWithValue("@id", id.ToString("N"));
        return await cmd.ExecuteScalarAsync(ct) is string json ? JsonSerializer.Deserialize<ExecutionRecord>(json, Json) : null;
    }
    /// <inheritdoc/>
    public async Task<ExecutionPage> QueryAsync(ExecutionQuery query, CancellationToken ct)
    {
        var q = query.Normalize();
        // 历史分析使用独立只读事务，避免长时间占用调度器的独占写连接。
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        var where = HistoryFilters(q, cmd);
        var clause = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);
        cmd.CommandText = "SELECT COUNT(*) FROM es_executions" + clause;
        var total = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        var page = ExecutionPage.Clamp(q, total);
        cmd.CommandText = "SELECT " + HistoryDocument(q) + " FROM es_executions" + clause +
            " ORDER BY created_ticks DESC,id DESC LIMIT @size OFFSET @offset";
        cmd.Parameters.AddWithValue("@size", q.PageSize);
        cmd.Parameters.AddWithValue("@offset", q.OffsetForPage(page));
        var rows = new List<ExecutionRecord>();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct))
                rows.Add(JsonSerializer.Deserialize<ExecutionRecord>(reader.GetString(0), Json)!);
        await tx.CommitAsync(ct);
        return new(rows, total, page, q.PageSize);
    }

    // 导出只读取元数据。一次快照内跨页取数，防止高频写入造成 OFFSET 漂移。
    private static string HistoryDocument(ExecutionQuery query) => query.ExportSummary
        ? "JSON_REMOVE(document,'$.Attempts','$.Snapshot.PayloadJson','$.LiveReport','$.Error','$.Review')"
        : "document";

    // 排名与普通分页必须在同一层应用状态、时间、搜索等筛选，然后才取对应页。
    private static List<string> HistoryFilters(ExecutionQuery q, MySqlCommand cmd)
    {
        var where = new List<string>();
        if (BindVisibility(cmd, q) is { } visibility) where.Add(visibility);
        if (q.JobId is { } job)
        {
            where.Add("job_id=@job");
            cmd.Parameters.AddWithValue("@job", job.ToString("N"));
        }
        if (q.TriggerId is { } trigger)
        {
            where.Add("document->>'$.TriggerId'=@trigger");
            cmd.Parameters.AddWithValue("@trigger", trigger.ToString("D"));
        }
        if (q.Status is { } status)
        {
            where.Add("document->'$.Status'=@status");
            cmd.Parameters.AddWithValue("@status", (int)status);
        }
        if (q.View == "active") where.Add("is_terminal=0");
        if (q.View == "failures") where.Add("document->'$.Status' IN (4,6)");
        if (q.MinDurationMs is { } min)
        {
            where.Add(DurationSql + " >= @min");
            cmd.Parameters.AddWithValue("@min", min);
        }
        if (q.MaxDurationMs is { } max)
        {
            where.Add(DurationSql + " <= @max");
            cmd.Parameters.AddWithValue("@max", max);
        }
        if (q.FromUtc is { } from)
        {
            where.Add("created_ticks>=@from");
            cmd.Parameters.AddWithValue("@from", from.UtcTicks);
        }
        if (q.ToUtc is { } to)
        {
            where.Add("created_ticks<@to");
            cmd.Parameters.AddWithValue("@to", to.UtcTicks);
        }
        if (!string.IsNullOrEmpty(q.Search))
        {
            // LOCATE 将下划线和百分号按普通字符处理，参数不参与 SQL 拼接。
            where.Add("""
                (LOCATE(@search,LOWER(document->>'$.Snapshot.Key'))>0
                OR LOCATE(@search,LOWER(document->>'$.Snapshot.Name'))>0
                OR LOCATE(@search,LOWER(document->>'$.Id'))>0)
                """);
            cmd.Parameters.AddWithValue("@search", q.Search.ToLowerInvariant());
        }
        return where;
    }

    // 分页与分时统计共用授权条件。全局账号只需扫描时间索引，无需读取 JSON 快照。
    private static string? BindVisibility(MySqlCommand cmd, ExecutionQuery scope)
    {
        if (scope.AllowedJobs == null && scope.AllowedGroups == null) return null;
        if (scope.AllowedJobs == null || scope.AllowedGroups == null) return "1=0";
        cmd.Parameters.AddWithValue("@jobs", JsonSerializer.Serialize(scope.AllowedJobs.Select(id => id.ToString("N"))));
        cmd.Parameters.AddWithValue("@groups", JsonSerializer.Serialize(scope.AllowedGroups));
        return "JSON_CONTAINS(@jobs,JSON_QUOTE(job_id)) AND JSON_CONTAINS(@groups,document->'$.Snapshot.Group')";
    }

    /// <inheritdoc/>
    public async Task<long[]> CountByTimeAsync(long[] starts, long through, ExecutionQuery scope, CancellationToken ct)
    {
        var counts = new long[starts.Length];
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var cmd = connection.CreateCommand();
        // INTERVAL 按递增边界二分定位。仅拼接服务端的参数序号，时间值和分组均由驱动绑定。
        var keys = new string[starts.Length];
        for (var i = 0; i < starts.Length; i++)
        {
            keys[i] = "@edge" + i;
            cmd.Parameters.AddWithValue(keys[i], starts[i] - starts[0]);
        }
        cmd.Parameters.AddWithValue("@origin", starts[0]);
        cmd.Parameters.AddWithValue("@through", through);
        cmd.CommandText = "SELECT INTERVAL(created_ticks - @origin," + string.Join(",", keys) + "), COUNT(*) " +
            "FROM es_executions WHERE created_ticks >= @origin AND created_ticks <= @through" +
            (BindVisibility(cmd, scope) is { } visibility ? " AND " + visibility : "") + " GROUP BY 1";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) counts[reader.GetInt32(0) - 1] = reader.GetInt64(1);
        return counts;
    }

    // 旧快照没有 DurationMs。拆出秒和七位小数，避免 MySQL DATETIME(6) 对第七位取整。
    // 所有调度时间均为 UTC。JSON null 需先排除，避免被数据库转换成零毫秒。
    private const string DurationSql = """
        (CASE WHEN JSON_TYPE(document->'$.StartedAtUtc')='STRING' AND JSON_TYPE(document->'$.CompletedAtUtc')='STRING'
         THEN COALESCE(CAST(document->>'$.DurationMs' AS SIGNED), GREATEST(0, (
            TIMESTAMPDIFF(SECOND,LEFT(document->>'$.StartedAtUtc',19),LEFT(document->>'$.CompletedAtUtc',19))*10000000
            + CAST(RPAD(REGEXP_SUBSTR(CONCAT(SUBSTRING(document->>'$.CompletedAtUtc',21,7),'0'),'^[0-9]+'),7,'0') AS SIGNED)
            - CAST(RPAD(REGEXP_SUBSTR(CONCAT(SUBSTRING(document->>'$.StartedAtUtc',21,7),'0'),'^[0-9]+'),7,'0') AS SIGNED)
         ) DIV 10000)) END)
        """;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<JobStatistics>> StatisticsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var cmd = connection.CreateCommand();
        // 只排序窄列，不传输日志或业务参数。窗口统计与最后一次结果使用相同读取快照。
        cmd.CommandText = $"""
            WITH summary AS (
                SELECT job_id,id,document->>'$.CompletedAtUtc' AS finished,
                       CAST(document->>'$.Status' AS SIGNED) AS state,
                       created_ticks >= @from AND created_ticks < @to AS included,
                       CASE WHEN created_ticks >= @from AND created_ticks < @to THEN {DurationSql} END AS duration_ms,
                       ROW_NUMBER() OVER (PARTITION BY job_id ORDER BY document->>'$.CompletedAtUtc' DESC,id DESC) AS pos
                FROM es_executions WHERE is_terminal=1
                    AND (@groups IS NULL OR JSON_CONTAINS(@groups,document->'$.Snapshot.Group'))
            )
            SELECT job_id,SUM(included),SUM(included AND state=3),SUM(included AND state IN (4,6)),
                   AVG(duration_ms),MAX(IF(pos=1,id,NULL)),MAX(IF(pos=1,state,NULL)),MAX(IF(pos=1,finished,NULL)), MAX(IF(state=3,finished,NULL))
            FROM summary GROUP BY job_id
            """;
        cmd.Parameters.AddWithValue("@groups", SchedulerAccess.Current is { Global: false } access ? JsonSerializer.Serialize(access.Groups) : null);
        cmd.Parameters.AddWithValue("@from", from.UtcTicks);
        cmd.Parameters.AddWithValue("@to", to.UtcTicks);
        var result = new List<JobStatistics>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(new(Guid.Parse(reader.GetString(0)), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetDouble(4), Guid.Parse(reader.GetString(5)),
                (ExecutionStatus)reader.GetInt32(6), DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture),
                reader.IsDBNull(8) ? null : DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture)));
        return result;
    }

    /// <inheritdoc/>
    public Task<Guid?> ResolveAsync(string key, CancellationToken ct) =>
        ReadOwnedAsync(() => ResolveKeyAsync(key, ct), ct);

    private async Task<Guid?> ResolveKeyAsync(string key, CancellationToken ct)
    {
        using var cmd = new MySqlCommand("""
            SELECT id FROM es_executions WHERE fire_key=@key
            UNION ALL SELECT execution_id FROM es_retired_keys WHERE fire_key=@key LIMIT 1
            """, Connection);
        cmd.Parameters.AddWithValue("@key", key);
        return await cmd.ExecuteScalarAsync(ct) is string id ? Guid.ParseExact(id, "N") : null;
    }

    /// <inheritdoc/>
    public Task<long> PruneAsync(DateTimeOffset before, int batch, CancellationToken ct) =>
        MaintainAsync(before, batch, HistoryCategory.All, false, ct);

    private async Task<long> MaintainCoreAsync(MySqlConnection db, long epoch, DateTimeOffset before,
        int batch, HistoryCategory category, bool archive, CancellationToken ct)
    {
        // 执行完成时间由引擎以 UTC 写入。向下取整到秒，保留边界秒内的记录。
        var filter = """
            FROM es_executions WHERE is_terminal=1 AND created_ticks<@ticks
            AND LEFT(document->>'$.CompletedAtUtc',19)<@before
            """;
        filter += category switch
        {
            HistoryCategory.Success => " AND document->'$.Status'=3",
            HistoryCategory.Failure => " AND document->'$.Status'=4",
            HistoryCategory.DeadLetter => " AND document->'$.Status'=6 AND document->>'$.Review.State'='resolved'",
            HistoryCategory.Other => " AND document->'$.Status' IN(5,7)",
            // 未解决死信仍需要现场日志排查，即使日志的独立保留期限更短也不能删除。
            HistoryCategory.Logs => " AND (document->'$.Status'<>6 OR document->>'$.Review.State'='resolved')" +
                " AND JSON_EXTRACT(document,'$.Attempts[*].Report.Logs[*]') IS NOT NULL",
            HistoryCategory.All => " AND (document->'$.Status'<>6 OR document->>'$.Review.State'='resolved')",
            HistoryCategory.Audit or HistoryCategory.Alerts or HistoryCategory.ArchiveCopies or
                HistoryCategory.EventReceipts or HistoryCategory.WorkflowRuns or HistoryCategory.OperationLogs or HistoryCategory.SpaceSamples => "",
            _ => throw new SchedulerValidationException("未知清理分类。")
        };
        if (category == HistoryCategory.SpaceSamples) filter = "FROM es_management WHERE at_ticks<@ticks AND action_name='空间基线' AND protected_config IS NULL";
        if (category == HistoryCategory.Audit) filter = "FROM es_management WHERE at_ticks<@ticks AND protected_config IS NULL AND action_name NOT IN ('告警','告警确认','渠道开关','空间基线')";
        if (category == HistoryCategory.Alerts) filter = "FROM es_management WHERE at_ticks<@ticks AND action_name='告警' AND protected_config IS NULL";
        if (category == HistoryCategory.ArchiveCopies) filter = "FROM es_archive_clock WHERE archived_at<@cold";
        if (category == HistoryCategory.OperationLogs) filter = "FROM es_operation_logs WHERE at_ticks<@ticks";
        if (category == HistoryCategory.EventReceipts) filter = "FROM es_event_receipts WHERE settled_ticks<@ticks";
        if (category == HistoryCategory.WorkflowRuns) filter = """
            FROM es_workflows WHERE finished=1 AND created_ticks<@ticks AND document->>'$.Status'='Succeeded'
            AND LEFT(document->>'$.CompletedAtUtc',19)<@before AND document->>'$.DefinitionId' IS NOT NULL
            """;
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await ConfirmMaintenanceOwnerAsync(tx, epoch, false, ct);
        using var cmd = db.CreateCommand();
        cmd.Parameters.AddWithValue("@cold", before.UtcDateTime);
        cmd.Transaction = tx;
        cmd.Parameters.AddWithValue("@ticks", before.UtcTicks);
        cmd.Parameters.AddWithValue("@before", before.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
        if (batch == 0)
        {
            cmd.CommandText = "SELECT COUNT(*) " + filter;
            var matches = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            await ConfirmMaintenanceOwnerAsync(tx, epoch, false, ct);
            return matches;
        }
        cmd.Parameters.AddWithValue("@batch", batch);
        if (category == HistoryCategory.ArchiveCopies)
        {
            // 升级前的归档没有写入时间。仅在空闲维护时为一小页旧记录补时钟，从今天起完整保留。
            var cursor = await IndexOlderArchivesAsync(cmd, batch, ct);
            cmd.CommandText = """
                DELETE a, c FROM es_archive a JOIN es_archive_clock c ON c.id=a.id
                JOIN (SELECT id FROM es_archive_clock WHERE archived_at<@cold
                      ORDER BY archived_at,id LIMIT @batch) due ON due.id=c.id
                """;
            var deleted = await cmd.ExecuteNonQueryAsync(ct);
            if ((deleted & 1) != 0) throw new InvalidOperationException("归档副本和时间索引不一致。");
            await ConfirmMaintenanceOwnerAsync(tx, epoch, true, ct);
            _archiveCursor = cursor;
            return deleted / 2;
        }
        if (category is HistoryCategory.EventReceipts or HistoryCategory.WorkflowRuns or HistoryCategory.OperationLogs)
        {
            cmd.CommandText = "DELETE " + filter + (category switch
            {
                HistoryCategory.EventReceipts => " ORDER BY settled_ticks,id LIMIT @batch",
                HistoryCategory.OperationLogs => " ORDER BY at_ticks,sequence_id LIMIT @batch",
                _ => " ORDER BY created_ticks,id LIMIT @batch"
            });
            var removed = await cmd.ExecuteNonQueryAsync(ct);
            await ConfirmMaintenanceOwnerAsync(tx, epoch, true, ct);
            return removed;
        }
        if (category == HistoryCategory.Alerts)
        {
            // 先锁定本批告警，再用同一份参数化主键集合移除确认及消息。预估和实删都只统计消息。
            cmd.CommandText = "SELECT entry_id " + filter + " ORDER BY sequence_id LIMIT @batch FOR UPDATE";
            var ids = new List<string>();
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct)) ids.Add(reader.GetString(0));
            if (ids.Count == 0) return 0;
            cmd.Parameters.AddWithValue("@ids", JsonSerializer.Serialize(ids));
            const string keys = "SELECT id FROM JSON_TABLE(@ids, '$[*]' COLUMNS (id CHAR(32) CHARACTER SET ascii PATH '$')) AS selected_ids";
            cmd.CommandText = "DELETE FROM es_management WHERE action_name='告警确认' AND protected_config IS NULL AND target IN (" + keys + ")";
            await cmd.ExecuteNonQueryAsync(ct);
            cmd.CommandText = "DELETE FROM es_management WHERE action_name='告警' AND protected_config IS NULL AND entry_id IN (" + keys + ")";
            var removed = await cmd.ExecuteNonQueryAsync(ct);
            if (removed != ids.Count) throw new InvalidOperationException("告警清理批次不一致。");
            await ConfirmMaintenanceOwnerAsync(tx, epoch, true, ct);
            return removed;
        }
        if (category is HistoryCategory.Audit or HistoryCategory.SpaceSamples)
        {
            cmd.CommandText = "DELETE " + filter + " ORDER BY at_ticks,sequence_id LIMIT @batch";
            var removed = await cmd.ExecuteNonQueryAsync(ct);
            await ConfirmMaintenanceOwnerAsync(tx, epoch, true, ct);
            return removed;
        }
        if (category == HistoryCategory.Logs)
        {
            // 仅删除日志数组，保留每次结果、异常与 HTTP 请求；版本号同步增加。
            cmd.CommandText = "SELECT document " + filter + " ORDER BY created_ticks,id LIMIT @batch FOR UPDATE";
            var rows = new List<ExecutionRecord>();
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
                while (await reader.ReadAsync(ct)) rows.Add(JsonSerializer.Deserialize<ExecutionRecord>(reader.GetString(0), Json)!);
            foreach (var e in rows)
            {
                var row = e with { Version = e.Version + 1, Attempts = [.. e.Attempts.Select(a => a.Report == null ? a : a with { Report = a.Report with { Logs = [] } })] };
                await UpsertAsync("es_executions", row.Id, row.Version, row, tx, ct, ("is_terminal", 1));
            }
            await ConfirmMaintenanceOwnerAsync(tx, epoch, true, ct);
            return rows.Count;
        }
        // 固定同一批主键，避免并发完成的任务进入后续语句。按索引只锁定满足条件的终态记录。
        cmd.CommandText = "SELECT id " + filter + " ORDER BY created_ticks,id LIMIT @batch FOR UPDATE";
        var selected = new List<string>(batch);
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) selected.Add(reader.GetString(0));
        cmd.Parameters.AddWithValue("@selected", JsonSerializer.Serialize(selected));
        filter = """
            FROM es_executions WHERE id IN
                (SELECT id FROM JSON_TABLE(@selected,'$[*]' COLUMNS(id CHAR(32) CHARACTER SET ascii COLLATE ascii_bin PATH '$')) AS chosen)
            """;
        var archived = 0;
        if (archive)
        {
            cmd.CommandText = "INSERT INTO es_archive_clock(id,archived_at) SELECT id,UTC_TIMESTAMP(6) " + filter;
            if (await cmd.ExecuteNonQueryAsync(ct) != selected.Count)
                throw new InvalidOperationException("归档时钟写入数量不一致。");
            cmd.CommandText = "INSERT INTO es_archive(id,document) SELECT id,document " + filter + " ORDER BY created_ticks,id LIMIT @batch";
            archived = await cmd.ExecuteNonQueryAsync(ct);
            // 归档与删除在同一事务，读取新写入的副本并校验反序列化和主键。
            cmd.CommandText = "SELECT a.id,a.document FROM es_archive a JOIN (SELECT id " + filter + " ORDER BY created_ticks,id LIMIT @batch) s ON a.id=s.id";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var checkedCount = 0;
            while (await reader.ReadAsync(ct))
            {
                if (JsonSerializer.Deserialize<ExecutionRecord>(reader.GetString(1), Json)?.Id != Guid.Parse(reader.GetString(0)))
                    throw new InvalidOperationException("归档校验失败。");
                checkedCount++;
            }
            if (checkedCount != archived) throw new InvalidOperationException("归档数量不一致。");
        }
        if (_retiredKeyDays > 0)
        {
            // 同事务保留有限期承诺，无期限的已有记录不参与回收。每批只扫描期限索引的头部。
            cmd.CommandText = """
                DELETE retired, expiry FROM es_retired_keys retired
                JOIN es_key_expiry expiry ON retired.fire_key=expiry.fire_key
                JOIN (SELECT fire_key FROM es_key_expiry WHERE expires_at<=UTC_TIMESTAMP(6)
                      ORDER BY expires_at,fire_key LIMIT @batch) due ON due.fire_key=expiry.fire_key
                """;
            await cmd.ExecuteNonQueryAsync(ct);
            cmd.CommandText = "INSERT INTO es_key_expiry(fire_key,expires_at) SELECT fire_key,DATE_ADD(UTC_TIMESTAMP(6),INTERVAL @days DAY) " +
                filter + " ORDER BY created_ticks,id LIMIT @batch";
            cmd.Parameters.AddWithValue("@days", _retiredKeyDays);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        cmd.CommandText = "INSERT INTO es_retired_keys(fire_key,execution_id) SELECT fire_key,id " +
            filter + " ORDER BY created_ticks,id LIMIT @batch";
        int saved = await cmd.ExecuteNonQueryAsync(ct);
        if (saved != selected.Count || archive && archived != saved) throw new InvalidOperationException("归档和去重键数量不一致。");
        if (saved > 0)
        {
            // 只删除刚才已经校验副本和持久化去重键的这一批记录。
            cmd.CommandText = "DELETE " + filter + " ORDER BY created_ticks,id LIMIT @batch";
            if (await cmd.ExecuteNonQueryAsync(ct) != saved) throw new InvalidOperationException("历史清理批次不一致。");
        }
        await ConfirmMaintenanceOwnerAsync(tx, epoch, true, ct);
        return saved;
    }
}
