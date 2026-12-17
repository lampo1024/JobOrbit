using Microsoft.Extensions.Hosting;

namespace JobOrbit;

/// <summary>随调度宿主启动的维护服务。关闭策略时只等待调度器信号，无需扫描存储。</summary>
internal sealed class HistoryRetentionService(SchedulerEngine engine) : BackgroundService
{
    /// <summary>在调度器初始化后恢复已保存的清理计划。</summary>
    /// <param name="stoppingToken">宿主停止令牌。</param><returns>直到停机才结束的维护任务。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await engine.RunRetentionAsync(stoppingToken); }
        catch (Exception) when (engine.Initialization?.Latest.State == "failed")
        {
            // 引擎已记录恢复错误。保留管理页面供管理员查看失败阶段。
        }
    }
}
