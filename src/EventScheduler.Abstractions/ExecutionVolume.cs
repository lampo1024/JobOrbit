namespace EventScheduler;

/// <summary>运行概览共用的任务量读取能力。由内存或 MySQL 存储计算相邻边界间的创建数，不加载执行正文。</summary>
public interface IExecutionVolumeStore
{
    /// <summary>每个执行只归入一个左闭右开区间，最后一段包含快照时刻。</summary>
    /// <param name="starts">严格递增的 UTC 起点，单位为 .NET 时钟周期。</param>
    /// <param name="through">统计截止时刻，单位与起点相同。</param>
    /// <param name="scope">由调度器传入的可见任务及历史分组范围。</param>
    /// <param name="ct">取消令牌。</param><returns>与起点顺序一致的计数，空区间补零。</returns>
    Task<long[]> CountByTimeAsync(long[] starts, long through, ExecutionQuery scope, CancellationToken ct);
}
