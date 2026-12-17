using System.Collections.Immutable;

namespace JobOrbit;

/// <summary>分组目录和调度覆盖值随 StoreChange 事务提交，各自使用独立的乐观版本。</summary>
public sealed record ConsoleState(long GroupVersion, ImmutableList<string> Groups, long SettingsVersion, RuntimeLimits? Limits)
{
    public static ConsoleState Empty { get; } = new(0, [], 0, null);

    // 旧版控制台文档只有 Limits。保留空值才能在升级后继续使用宿主的调度与告警默认值。
    public RuntimePolicy? Policy { get; init; }
    public ImmutableList<SettingsRevision> Revisions { get; init; } = [];

    // 清理策略独立版本化，回滚调度参数不能意外重新开启删除操作。
    public long MaintenanceVersion { get; init; }
    public RetentionPolicy? Maintenance { get; init; }
    public ImmutableList<MaintenanceRun> MaintenanceRuns { get; init; } = [];
}

/// <summary>控制台只可调整单写者支持热更新的选项，避免序列化含凭据的宿主配置。</summary>
public sealed record RuntimeLimits(
    [property: System.Text.Json.Serialization.JsonRequired] int PendingLimit,
    [property: System.Text.Json.Serialization.JsonRequired] int DispatchesPerSecond,
    [property: System.Text.Json.Serialization.JsonRequired] int PauseAfterFailures,
    [property: System.Text.Json.Serialization.JsonRequired] int DrainTimeoutSeconds,
    [property: System.Text.Json.Serialization.JsonRequired] bool SkipOnOverflow);

/// <summary>
/// 与 RuntimeLimits 一起由调度器原子切换的派发与告警策略。仅包含安全的标量，
/// 不允许控制台改写宿主的线程池、连接串、渠道地址或凭据。
/// </summary>
public sealed record RuntimePolicy
{
    /// <summary>当前节点保留的实时执行日志条数。旧版本没有该字段，升级时沿用宿主配置。</summary>
    public int? ExecutionLogCapacity { get; init; }
    // 原有字段必须随策略提交，避免不完整请求将开关隐式置为关闭。
    public required bool DispatchEnabled { get; init; }
    public required bool ManualRunsEnabled { get; init; }
    public required bool PriorityEnabled { get; init; }
    public required bool NotificationsEnabled { get; init; }
    public required int ConcurrencyLimit { get; init; }
    public required int CommandBatchSize { get; init; }
    public required int DueBatchSize { get; init; }
    public required int AlertAfterFailures { get; init; }
    public required int AlertCooldownMinutes { get; init; }
    public required int SlowExecutionSeconds { get; init; }
    public required int AlertQueueThreshold { get; init; }
    public required int AlertDelaySeconds { get; init; }
}

/// <summary>管理页用已生效的版本生成差异预览。回退也要经过当前版本检查并产生新版本。</summary>
public sealed record SettingsRevision(long Version, DateTimeOffset ChangedAtUtc, string Actor,
    bool Reset, RuntimeLimits Limits, RuntimePolicy Policy);

/// <summary>声明存储会原子持久化 StoreChange.Console。第三方存储未实现时拒绝写入，避免重启丢失。</summary>
public interface IConsoleStore
{
    /// <summary>由调度器取得所有权后读取的初始状态。</summary>
    ConsoleState SavedConsole { get; }
}
