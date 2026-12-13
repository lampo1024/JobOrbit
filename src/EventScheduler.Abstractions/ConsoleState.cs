using System.Collections.Immutable;

namespace EventScheduler;

/// <summary>分组目录和调度覆盖值随 StoreChange 事务提交，各自使用独立的乐观版本。</summary>
public sealed record ConsoleState(long GroupVersion, ImmutableList<string> Groups, long SettingsVersion, RuntimeLimits? Limits)
{
    public static ConsoleState Empty { get; } = new(0, [], 0, null);
}

/// <summary>控制台只可调整单写者支持热更新的选项，避免序列化含凭据的宿主配置。</summary>
public sealed record RuntimeLimits(
    [property: System.Text.Json.Serialization.JsonRequired] int PendingLimit,
    [property: System.Text.Json.Serialization.JsonRequired] int DispatchesPerSecond,
    [property: System.Text.Json.Serialization.JsonRequired] int PauseAfterFailures,
    [property: System.Text.Json.Serialization.JsonRequired] int DrainTimeoutSeconds,
    [property: System.Text.Json.Serialization.JsonRequired] bool SkipOnOverflow);

/// <summary>声明存储会原子持久化 StoreChange.Console。第三方存储未实现时拒绝写入，避免重启丢失。</summary>
public interface IConsoleStore
{
    /// <summary>由调度器取得所有权后读取的初始状态。</summary>
    ConsoleState SavedConsole { get; }
}
