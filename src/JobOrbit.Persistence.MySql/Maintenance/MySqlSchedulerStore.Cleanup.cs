using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>隔离大表预览和清理，独立小连接池与主调度连接互不占用，数据库行锁仅覆盖一批。</summary>
public sealed partial class MySqlSchedulerStore : IIsolatedMaintenance
{
    long? IIsolatedMaintenance.MaintenanceEpoch => Owner?.Epoch;

    // 只允许一项清理或预览执行，避免重复点击时在业务连接池中排队。
    private readonly SemaphoreSlim _maintenanceSlot = new(1, 1);

    /// <inheritdoc/>
    public async Task<long> MaintainAsync(DateTimeOffset before, int batch, HistoryCategory category, bool archive, CancellationToken ct)
    {
        if (batch is < 0 or > 500) throw new SchedulerValidationException("单批维护最多处理 500 条记录。");
        var epoch = Owner?.Epoch ?? throw new SchedulerValidationException("调度存储尚未就绪。");
        if (!await _maintenanceSlot.WaitAsync(0, ct)) throw new SchedulerValidationException("正在执行其他维护查询，请稍后重试。");
        try
        {
            var options = new MySqlConnectionStringBuilder(connectionString)
            {
                MinimumPoolSize = 0, MaximumPoolSize = 2, Pooling = true, ConnectionReset = true,
                ConnectionTimeout = 5, DefaultCommandTimeout = 10
            };
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(20));
            await using var db = new MySqlConnection(options.ConnectionString);
            await db.OpenAsync(budget.Token);
            using var setup = new MySqlCommand("SET SESSION innodb_lock_wait_timeout=2", db);
            await setup.ExecuteNonQueryAsync(budget.Token);
            return await MaintainCoreAsync(db, epoch, before, batch, category, archive, budget.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SchedulerValidationException("维护批次超时，请缩小批次或稍后重试。");
        }
        finally { _maintenanceSlot.Release(); }
    }

    private string? _archiveCursor = "";

    // 每次只走归档主键的一页，同一进程扫描完毕即停止，提交成功后外层才会推进游标。
    private async Task<string?> IndexOlderArchivesAsync(MySqlCommand cmd, int batch, CancellationToken ct)
    {
        if (_archiveCursor == null) return null;
        cmd.Parameters.AddWithValue("@cursor", _archiveCursor);
        cmd.CommandText = "SELECT id FROM es_archive WHERE id>@cursor ORDER BY id LIMIT @batch";
        var count = 0;
        var last = _archiveCursor;
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) { last = reader.GetString(0); count++; }
        if (count == 0) return null;
        cmd.Parameters.AddWithValue("@last", last);
        cmd.CommandText = """
            INSERT INTO es_archive_clock(id,archived_at)
            SELECT a.id, UTC_TIMESTAMP(6) FROM es_archive a LEFT JOIN es_archive_clock c ON c.id=a.id
            WHERE a.id>@cursor AND a.id<=@last AND c.id IS NULL
            """;
        await cmd.ExecuteNonQueryAsync(ct);
        return count < batch ? null : last;
    }

    // 维护连接从不持有调度独占锁。长查询期间不锁 es_owner，提交前短暂锁住所有权行复核世代及实际会话。
    private static async Task ConfirmMaintenanceOwnerAsync(MySqlTransaction tx, long epoch, bool commit, CancellationToken ct)
    {
        const string sql = """
            SELECT 1 FROM es_owner WHERE slot=1 AND epoch=@epoch
                AND IS_USED_LOCK(CONCAT('es:', LEFT(SHA2(DATABASE(), 256), 60)))=session_id
            """;
        using var check = new MySqlCommand(commit ? sql + " FOR SHARE" : sql, tx.Connection, tx);
        check.Parameters.AddWithValue("@epoch", epoch);
        if (await check.ExecuteScalarAsync(ct) == null)
            throw new SchedulerValidationException("清理期间调度所有权已变更，停止本次维护。");
        if (commit) await tx.CommitAsync(ct);
    }
}
