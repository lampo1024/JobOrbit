using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace EventScheduler.Persistence.MySql;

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
    internal void Validate()
    {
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
    public static SchedulerBuilder AddEventScheduler(this IServiceCollection services,
        IConfiguration configuration, Action<SchedulerOptions>? configure = null, string sectionName = "Scheduler")
    {
        var section = configuration.GetSection(sectionName);
        var storage = section.GetSection("Storage").Get<SchedulerStorageOptions>() ?? new();
        if (!Enum.IsDefined(storage.Provider) || storage.Schema is null)
            throw new ArgumentException("Invalid Scheduler:Storage configuration.");
        storage.Schema.Validate();
        var connection = string.IsNullOrWhiteSpace(storage.ConnectionString)
            ? configuration.GetConnectionString(storage.ConnectionStringName) : storage.ConnectionString;
        var useMySql = storage.Provider == SchedulerStorageProvider.MySql ||
            (storage.Provider == SchedulerStorageProvider.Auto && !string.IsNullOrWhiteSpace(connection));
        if (useMySql) MySqlSession.ValidateConnectionString(connection);
        var builder = services.AddEventScheduler(o => { section.Bind(o); configure?.Invoke(o); });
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

    internal static async Task<MySqlConnection> OpenOwnedAsync(string connectionString, CancellationToken ct, bool wait = false)
    {
        ValidateConnectionString(connectionString);
        var builder = new MySqlConnectionStringBuilder(connectionString) { Pooling = false };
        var connection = new MySqlConnection(builder.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            // 与旧版完全相同的锁名；迁移和正常调度互斥，禁止跨会话迁移。
            using var owner = new MySqlCommand("SELECT GET_LOCK(CONCAT('es:', LEFT(SHA2(DATABASE(), 256), 60)), @seconds)", connection);
            owner.Parameters.AddWithValue("@seconds", wait ? 2 : 0);
            object? acquired;
            do { acquired = await owner.ExecuteScalarAsync(ct); }
            while (wait && acquired != null && acquired != DBNull.Value && Convert.ToInt32(acquired) == 0);
            if (acquired is null || acquired is DBNull || Convert.ToInt32(acquired) != 1)
                throw new InvalidOperationException("Another scheduler or migration owns this database.");
            return connection;
        }
        catch { await connection.DisposeAsync(); throw; }
    }
}
