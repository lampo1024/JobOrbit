using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JobOrbit;

/// <summary>随调度宿主启动的维护服务。关闭策略时只等待调度器信号，无需扫描存储。</summary>
internal sealed class HistoryRetentionService(SchedulerEngine engine, ILogger<HistoryRetentionService> logger) : BackgroundService
{
    /// <summary>在调度器初始化后恢复已保存的清理计划。</summary>
    /// <param name="stoppingToken">宿主停止令牌。</param><returns>直到停机才结束的维护任务。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await engine.RunRetentionAsync(stoppingToken); return; }
                catch (SchedulerValidationException ex) when (ex.Code == "unavailable" && ex.RetryAfterSeconds is > 0)
                {
                    // 暂时断线时保留后台维护能力，永久故障仍由外层停止服务且不影响宿主。
                    await Task.Delay(TimeSpan.FromSeconds(ex.RetryAfterSeconds.Value), stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            // 调度器启动失败或停机时，维护线程不能把同一故障再次传播给业务宿主。
            logger.LogError(ex, "JobOrbit 自动维护已停止，请检查调度器工作日志。");
        }
    }
}
