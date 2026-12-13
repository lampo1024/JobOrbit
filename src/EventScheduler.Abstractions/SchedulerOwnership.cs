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

/// <summary>主备名册使用会话标识区分同名节点，公开的令牌仅用于定位主节点世代。</summary>
public sealed record SchedulerNode(string Id, string Name, string Role, string State, long? Epoch,
    DateTimeOffset? StartedAtUtc, DateTimeOffset? HeartbeatUtc);

/// <summary>可选的跨进程节点目录，由持久化层按数据库时钟判断已登记节点的健康度。</summary>
public interface INodeDirectory
{
    /// <summary>在独立只读连接上获取主节点及近期登记的等待会话。</summary>
    /// <param name="ct">查询取消令牌。</param><returns>不含连接参数的节点清单。</returns>
    Task<SchedulerNode[]> ReadNodesAsync(CancellationToken ct);
}
