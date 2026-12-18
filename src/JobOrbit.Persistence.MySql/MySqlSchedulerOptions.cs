using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

public enum SchemaMode { Auto, Validate }

/// <summary>Auto 自动初始化及升级；Validate 只验证，禁止 DDL。</summary>
public sealed class MySqlSchemaOptions
{
    public SchemaMode Mode { get; set; } = SchemaMode.Auto;
    /// <summary>备节点在启动阶段持续等待独占锁。关闭时仍然立即拒绝重复启动。</summary>
    public bool WaitForOwner { get; set; }
    /// <summary>启用后由调度循环更新心跳，便于外部进程识别阻塞。</summary>
    public int HeartbeatSeconds { get; set; }
    /// <summary>运维面板可见的实例名，不应包含连接信息。</summary>
    public string NodeName { get; set; } = Environment.MachineName + "-" + Environment.ProcessId;
    public int CommandTimeoutSeconds { get; set; } = 120;
    /// <summary>恢复时允许加载的未完成执行上限。0 表示沿用原有容量策略，超限时保留全部记录并拒绝部分恢复。</summary>
    public int MaxRecoveryExecutions { get; set; }
    /// <summary>启用分批恢复时每页的记录数。0 沿用旧的完整快照。</summary>
    public int RecoveryPageSize { get; set; }
    /// <summary>恢复页累计 JSON 字符串字节预算，0 仅按记录数限制。</summary>
    public long RecoveryBytesLimit { get; set; }
    /// <summary>运行期写入或心跳断线后最多尝试重新取得原所有权的次数。默认不重连。</summary>
    public int ReconnectAttempts { get; set; }
    internal void Validate()
    {
        if (RecoveryPageSize is < 0 or > 1024 || RecoveryBytesLimit < 0 ||
            RecoveryBytesLimit > 0 && RecoveryPageSize == 0 || ReconnectAttempts is < 0 or > 8)
            throw new ArgumentException("请检查恢复页大小、恢复字节预算与重连次数。");
        if (MaxRecoveryExecutions < 0) throw new ArgumentOutOfRangeException(nameof(MaxRecoveryExecutions));
        if (HeartbeatSeconds is < 0 or > 300 || string.IsNullOrWhiteSpace(NodeName) || NodeName.Length > 128 || !Enum.IsDefined(Mode) || CommandTimeoutSeconds is < 1 or > 3600)
            throw new ArgumentOutOfRangeException(nameof(MySqlSchemaOptions));
    }
}

public enum SchedulerStorageProvider { Auto, Memory, MySql }

public sealed class SchedulerStorageOptions
{
    public SchedulerStorageProvider Provider { get; set; } = SchedulerStorageProvider.Auto;
    public string ConnectionStringName { get; set; } = "Scheduler";
    public string? ConnectionString { get; set; }
    public MySqlSchemaOptions Schema { get; set; } = new();
}

/// <summary>配置只在启动时读取。直接连接字符串优先于命名连接字符串。</summary>
public static class SchedulerConfigurationExtensions
{
    public static SchedulerBuilder AddJobOrbit(this IServiceCollection services,
        IConfiguration configuration, Action<SchedulerOptions>? configure = null, string sectionName = "Scheduler")
    {
        var section = configuration.GetSection(sectionName);
        var storage = section.GetSection("Storage").Get<SchedulerStorageOptions>() ?? new();
        if (!Enum.IsDefined(storage.Provider) || storage.Schema is null)
            throw new ArgumentException("Invalid Scheduler:Storage configuration.");
        storage.Schema.Validate();
        if (sectionName.Equals("JobOrbit", StringComparison.OrdinalIgnoreCase) && section["Storage:ConnectionStringName"] == null)
            storage.ConnectionStringName = "JobOrbit";
        var connection = string.IsNullOrWhiteSpace(storage.ConnectionString)
            ? configuration.GetConnectionString(storage.ConnectionStringName) : storage.ConnectionString;
        var useMySql = storage.Provider == SchedulerStorageProvider.MySql ||
            (storage.Provider == SchedulerStorageProvider.Auto && !string.IsNullOrWhiteSpace(connection));
        if (useMySql) MySqlSession.ValidateConnectionString(connection);
        var builder = services.AddJobOrbit(o => { section.Bind(o); configure?.Invoke(o); });
        return useMySql ? builder.UseMySql(connection!, storage.Schema) : builder;
    }
}

internal static class MySqlSession
{
    internal static void ValidateConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("MySql storage requires a connection string.");
        var builder = new MySqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.Database))
            throw new ArgumentException("Specify an existing scheduler database in the connection string.");
    }

    /// <summary>首次尝试立即取锁，仅在显式配置等待且被占用时登记备机。</summary>
    /// <param name="connectionString">调度库连接。</param><param name="ct">启动取消令牌。</param>
    /// <param name="standbyName">为空时遇到已有所有者立即失败。</param><returns>持有独占锁的非池化连接。</returns>
    internal static async Task<MySqlConnection> OpenOwnedAsync(string connectionString, CancellationToken ct, string? standbyName = null)
    {
        ValidateConnectionString(connectionString);
        var builder = new MySqlConnectionStringBuilder(connectionString) { Pooling = false };
        var connection = new MySqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            // 与旧版完全相同的锁名；迁移和正常调度互斥，禁止跨会话迁移。
            using var owner = new MySqlCommand("SELECT GET_LOCK(CONCAT('es:', LEFT(SHA2(DATABASE(), 256), 60)), @seconds)", connection);
            var seconds = owner.Parameters.AddWithValue("@seconds", 0);
            var acquired = await owner.ExecuteScalarAsync(ct);
            if (standbyName != null)
            {
                // 备机只写自己的会话登记，绝不修改所有权或调度表。首次并发建库时允许主机尚未建表。
                using var pulse = new MySqlCommand("""
                    INSERT INTO es_standby(session_id,node_name,started_utc,heartbeat_utc)
                    VALUES(CONNECTION_ID(),@name,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))
                    ON DUPLICATE KEY UPDATE node_name=@name,heartbeat_utc=UTC_TIMESTAMP(6)
                    """, connection);
                pulse.Parameters.AddWithValue("@name", standbyName);
                seconds.Value = 2;
                while (acquired != null && acquired != DBNull.Value && Convert.ToInt32(acquired) == 0)
                {
                    try { await pulse.ExecuteNonQueryAsync(ct); }
                    catch (MySqlException ex) when (ex.Number == 1146) { /* 旧版本或迁移中，下一次等待时重试。 */ }
                    acquired = await owner.ExecuteScalarAsync(ct);
                }
            }
            if (acquired is null || acquired is DBNull || Convert.ToInt32(acquired) != 1)
                throw new InvalidOperationException("Another scheduler or migration owns this database.");
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }
}
