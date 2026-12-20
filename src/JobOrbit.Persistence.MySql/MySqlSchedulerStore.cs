using System.Text.Json;
using MySqlConnector;
using System.Data;

namespace JobOrbit.Persistence.MySql;

/// <summary>独占连接 + MySQL advisory lock，防止同一数据库被两个正常调度器同时启动。
/// 写入前验证会话与递增令牌，连接丢失时默认停止，显式配置时核对提交回执和世代。仅在启动时根据 SchemaMode 执行迁移。</summary>
public sealed partial class MySqlSchedulerStore(string connectionString, MySqlSchemaOptions? schemaOptions = null) : ISchedulerStore, IWorkflowStore, ISchedulerOwnership, IInitializingStore
{
    /// <inheritdoc/>
    public async Task<WorkflowRecord?> FindWorkflowAsync(Guid id, CancellationToken ct)
    {
        using var command = new MySqlCommand("SELECT document FROM es_workflows WHERE id=@id", Connection);
        command.Parameters.AddWithValue("@id", id.ToString("N"));
        return await command.ExecuteScalarAsync(ct) is string data ? JsonSerializer.Deserialize<WorkflowRecord>(data, Json) : null;
    }
    /// <inheritdoc/>
    public ConsoleState SavedConsole { get; private set; } = ConsoleState.Empty;
    private MySqlConnection? _connection;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);
    private MySqlConnection Connection => _connection ?? throw new InvalidOperationException("Store not open.");

    /// <inheritdoc/>
    public Task<StoreSnapshot> OpenAsync(CancellationToken ct) => OpenCoreAsync(null, ct);

    /// <inheritdoc/>
    Task<StoreSnapshot> IInitializingStore.OpenAsync(SchedulerInitialization progress, CancellationToken ct) =>
        OpenCoreAsync(progress, ct);

    // 进度通道不参与锁和迁移逻辑，独立 Worker 和带控制台的宿主走相同的事务路径。
    private async Task<StoreSnapshot> OpenCoreAsync(SchedulerInitialization? progress, CancellationToken ct)
    {
        if (_connection is not null) throw new InvalidOperationException("Store already open.");
        var options = schemaOptions ?? new MySqlSchemaOptions();
        options.Validate();
        progress?.Report(8, "连接 MySQL 并获取调度独占锁");
        _storageState = options.WaitForOwner ? "Standby" : "Connecting";
        var connection = await MySqlSession.OpenOwnedAsync(connectionString, ct, options.WaitForOwner ? options.NodeName : null);
        _storageState = null;
        _connection = connection;
        try
        {
            progress?.Report(15, "已连接 MySQL，检查服务器版本和迁移记录");
            await MySqlSchemaManager.EnsureAsync(connection, options, ct, progress);
            progress?.Report(68, "表结构校验通过，获取节点所有权");
            // 已持有独占锁。只读恢复索引，超限时不加载任何执行正文、不写入新的所有权世代。
            if (options.MaxRecoveryExecutions > 0)
            {
                using var check = new MySqlCommand(
                    "SELECT 1 FROM es_executions WHERE is_terminal=0 LIMIT 1 OFFSET @cap", connection);
                check.Parameters.AddWithValue("@cap", options.MaxRecoveryExecutions);
                if (await check.ExecuteScalarAsync(ct) != null)
                {
                    const string reason = "未完成执行数超过 MaxRecoveryExecutions，已保留全部数据。请核对可用内存与恢复上限。";
                    progress?.StorageLog?.Write("恢复", reason, level: Microsoft.Extensions.Logging.LogLevel.Error);
                    throw new SchedulerValidationException(reason);
                }
            }
            await ClaimAsync(options, ct);
            progress?.Report(72, "加载已有任务、触发器和执行快照");
            SavedConsole = (await ReadAsync<ConsoleState>("SELECT document FROM es_console WHERE slot=1", null, ct))
                .SingleOrDefault() ?? ConsoleState.Empty;
            var jobs = await ReadAsync<JobRecord>("SELECT document FROM es_jobs", null, ct);
            var triggers = await ReadAsync<TriggerRecord>("SELECT document FROM es_triggers", null, ct);
            var active = progress != null && options.RecoveryPageSize > 0
                ? new List<ExecutionRecord>() : await ReadAsync<ExecutionRecord>("SELECT document FROM es_executions WHERE is_terminal=0 ORDER BY created_ticks,id", null, ct);
            var flows = await ReadAsync<WorkflowRecord>("""
                (SELECT document FROM es_workflows WHERE finished=0)
                UNION ALL (SELECT document FROM es_workflows WHERE finished=1 ORDER BY created_ticks DESC,id DESC LIMIT 100)
                """, null, ct);
            return new(jobs, triggers, active, flows);
        }
        catch { await DisposeAsync(); throw; }
    }
    private async Task WriteAsync(StoreChange change, string? token, CancellationToken ct)
    {
        // 所有方法仅由调度器单写者调用；同一连接确保锁与写事务在同一会话。
        await using var tx = await Connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await VerifyOwnerAsync(tx, ct);
        foreach (var j in change.Jobs ?? [])
            await UpsertAsync("es_jobs", j.Id, j.Version, j, tx, ct, ("job_key", j.Definition.Key));
        foreach (var t in change.Triggers ?? [])
            await UpsertAsync("es_triggers", t.Id, t.Version, t, tx, ct, ("job_id", t.JobId.ToString("N")));
        foreach (var e in change.Executions ?? [])
            await UpsertAsync("es_executions", e.Id, e.Version, e, tx, ct,
                ("job_id", e.JobId.ToString("N")), ("fire_key", e.FireKey),
                ("is_terminal", e.IsTerminal ? 1 : 0), ("created_ticks", e.CreatedAtUtc.UtcTicks));
        if (change.Workflow is { } flow)
            await UpsertAsync("es_workflows", flow.Id, flow.Version, flow, tx, ct,
                ("finished", flow.Status is "Succeeded" or "Failed" ? 1 : 0), ("created_ticks", flow.CreatedAtUtc.UtcTicks));
        if (change.Console != null)
        {
            using var save = new MySqlCommand("""
                INSERT INTO es_console(slot,document) VALUES(1,@data) ON DUPLICATE KEY UPDATE document=@data
                """, Connection, tx);
            save.Parameters.AddWithValue("@data", JsonSerializer.Serialize(change.Console, Json));
            await save.ExecuteNonQueryAsync(ct);
        }
        foreach (var entry in change.Entries ?? []) await InsertManagementAsync(entry, tx, ct);
        if (change.Delivery is { } item)
            await UpsertAsync("es_event_receipts", item.Receipt.Id, item.Version, item, tx, ct,
                ("next_ticks", (object?)item.Receipt.NextAttemptUtc?.UtcTicks ?? DBNull.Value),
                ("settled_ticks", (object?)item.SettledAtUtc?.UtcTicks ?? DBNull.Value));
        if (token != null)
        {
            using var receipt = new MySqlCommand("""
                INSERT INTO es_commit_receipt(slot,token) VALUES(1,@token) ON DUPLICATE KEY UPDATE token=@token
                """, Connection, tx);
            receipt.Parameters.AddWithValue("@token", token);
            await receipt.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        if (change.Console != null) SavedConsole = change.Console;
    }
    private async Task UpsertAsync<T>(string table, Guid id, long version, T record, MySqlTransaction tx,
        CancellationToken ct, params (string Name, object Value)[] columns)
    {
        using var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        // table/column names 只来自本类固定常量，用户数据全部参数化。
        if (version == 1)
            cmd.CommandText = $"INSERT INTO {table} (id,version,document,{string.Join(",", columns.Select(c => c.Name))}) VALUES (@id,@version,@document,{string.Join(",", columns.Select(c => "@" + c.Name))})";
        else
        {
            cmd.CommandText = $"UPDATE {table} SET version=@version,document=@document,{string.Join(",", columns.Select(c => c.Name + "=@" + c.Name))} WHERE id=@id AND version=@previous";
            cmd.Parameters.AddWithValue("@previous", version - 1);
        }
        cmd.Parameters.AddWithValue("@id", id.ToString("N"));
        cmd.Parameters.AddWithValue("@version", version);
        cmd.Parameters.AddWithValue("@document", JsonSerializer.Serialize(record, Json));
        foreach (var c in columns) cmd.Parameters.AddWithValue("@" + c.Name, c.Value);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException($"Version conflict: {table}/{id}");
    }
    private async Task<List<T>> ReadAsync<T>(string sql, Action<MySqlCommand>? bind, CancellationToken ct) where T : class
    {
        using var cmd = new MySqlCommand(sql, Connection);
        bind?.Invoke(cmd);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var result = new List<T>();
        while (await reader.ReadAsync(ct))
            result.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), Json) ?? throw new InvalidOperationException("Invalid persisted JSON."));
        return result;
    }
    public Task<ExecutionRecord?> FindExecutionAsync(Guid id, CancellationToken ct)
        => ReadOwnedAsync(async () => (await ReadAsync<ExecutionRecord>("SELECT document FROM es_executions WHERE id=@id", c => c.Parameters.AddWithValue("@id", id.ToString("N")), ct)).SingleOrDefault(), ct);
    public async Task<ExecutionRecord?> FindByFireKeyAsync(string key, CancellationToken ct)
        => (await ReadAsync<ExecutionRecord>("SELECT document FROM es_executions WHERE fire_key=@key", c => c.Parameters.AddWithValue("@key", key), ct)).SingleOrDefault();
    public async Task<IReadOnlyList<ExecutionRecord>> HistoryAsync(Guid? jobId, int limit, CancellationToken ct)
        => await ReadAsync<ExecutionRecord>(jobId.HasValue
            ? "SELECT document FROM es_executions WHERE job_id=@job ORDER BY created_ticks DESC,id DESC LIMIT @limit"
            : "SELECT document FROM es_executions ORDER BY created_ticks DESC,id DESC LIMIT @limit", c =>
            {
                if (jobId.HasValue) c.Parameters.AddWithValue("@job", jobId.Value.ToString("N"));
                c.Parameters.AddWithValue("@limit", limit);
            }, ct);
    public async ValueTask DisposeAsync()
    {
        var connection = Interlocked.Exchange(ref _connection, null);
        // Pooling=false，关闭物理连接自动释放 advisory lock。
        if (connection is not null) await connection.DisposeAsync();
    }
}

public static class MySqlSchedulerExtensions
{
    public static SchedulerBuilder UseMySql(this SchedulerBuilder builder, string connectionString, MySqlSchemaOptions? schemaOptions = null)
    {
        MySqlSession.ValidateConnectionString(connectionString);
        schemaOptions ??= new(); schemaOptions.Validate();
        return builder.UseStore(_ => new MySqlSchedulerStore(connectionString, schemaOptions));
    }
}
