namespace EventScheduler;

/// <summary>供调度引擎使用的可选所有权扩展。心跳由单写者驱动，避免调度循环阻塞时误报健康。</summary>
public interface ISchedulerOwnership
{
    /// <summary>心跳间隔，为零时不主动唤醒。</summary>
    int HeartbeatSeconds { get; }
    /// <summary>当前会话获取的令牌及最近成功的心跳。</summary>
    SchedulerOwner? Owner { get; }
    /// <summary>在所有者的独占连接上续报心跳，令牌失效时终止调度。</summary>
    /// <param name="ct">停止令牌。</param><returns>本次续报任务。</returns>
    Task HeartbeatAsync(CancellationToken ct);
}

/// <summary>当前调度实例的公开元数据，不包含数据库连接参数。</summary>
public sealed record SchedulerOwner(string Name, long Epoch, DateTimeOffset? HeartbeatUtc);
