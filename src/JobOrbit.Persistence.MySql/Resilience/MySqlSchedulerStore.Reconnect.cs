using System.Data;
using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>在单写者内部暂停命令处理。只有能证明未发生主备切换、事务状态已确认时才继续使用内存索引。</summary>
public sealed partial class MySqlSchedulerStore
{
    private bool Recoverable(Exception ex) => schemaOptions?.ReconnectAttempts > 0 && Owner != null &&
        (ex is MySqlException { IsTransient: true } or IOException or TimeoutException ||
         _connection?.State is ConnectionState.Broken or ConnectionState.Closed);

    // 当前引擎没有其他并行写入。锁保护下读取最后一次提交的随机标识，覆盖 COMMIT 成功但应答丢失的情况。
    private async Task<bool> ReconnectAsync(string? token, CancellationToken ct)
    {
        _storageState = "Reconnecting";
        var options = schemaOptions!;
        var epoch = Owner!.Epoch;
        await DisposeAsync();
        for (var attempt = 0; attempt < options.ReconnectAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(Math.Min(8000, 250 << attempt) + Random.Shared.Next(200), ct);
            try
            {
                // 运行期不得等待另一主机让位。获取失败立即交给人工核对。
                _connection = await MySqlSession.OpenOwnedAsync(connectionString, ct);
                using var check = new MySqlCommand("""
                    SELECT epoch,(SELECT token FROM es_commit_receipt WHERE slot=1)
                    FROM es_owner WHERE slot=1
                    """, Connection) { CommandTimeout = options.CommandTimeoutSeconds };
                bool committed;
                await using (var reader = await check.ExecuteReaderAsync(ct))
                {
                    if (!await reader.ReadAsync(ct) || reader.GetInt64(0) != epoch)
                        throw new InvalidOperationException("已有其他节点接管，必须重新加载调度状态。");
                    committed = token != null && !reader.IsDBNull(1) && reader.GetString(1) == token;
                }
                await ClaimAsync(options, ct);
                _storageState = null;
                return committed;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && attempt + 1 < options.ReconnectAttempts &&
                ex is MySqlException or IOException or TimeoutException)
            {
                await DisposeAsync();
            }
            catch
            {
                // 旧主发现世代已变时立刻释放临时连接，不能在等待业务处理器退出期间占住独占锁。
                await DisposeAsync();
                throw;
            }
        }
        throw new InvalidOperationException("调度存储无法恢复，需人工核对。");
    }

    /// <inheritdoc/>
    public async Task CommitAsync(StoreChange change, CancellationToken ct)
    {
        var token = schemaOptions?.ReconnectAttempts > 0 ? Guid.NewGuid().ToString("N") : null;
        try { await WriteAsync(change, token, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && Recoverable(ex))
        {
            if (!await ReconnectAsync(token, ct)) await WriteAsync(change, token, ct);
            else if (change.Console != null) SavedConsole = change.Console;
        }
    }

    /// <inheritdoc/>
    public async Task HeartbeatAsync(CancellationToken ct)
    {
        try { await PulseAsync(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && Recoverable(ex))
        {
            await ReconnectAsync(null, ct);
        }
    }

    private async Task<T> ReadOwnedAsync<T>(Func<Task<T>> read, CancellationToken ct)
    {
        try { return await read(); }
        catch (Exception ex) when (!ct.IsCancellationRequested && Recoverable(ex))
        {
            await ReconnectAsync(null, ct);
            return await read();
        }
    }
}
