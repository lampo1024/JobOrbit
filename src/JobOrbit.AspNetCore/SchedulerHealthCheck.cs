using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace JobOrbit;

/// <summary>只汇报调度就绪状态，宿主可用标签将其从进程存活探针中排除。</summary>
public sealed class SchedulerHealthCheck(SchedulerEngine engine) : IHealthCheck
{
    /// <summary>直接读取引擎快照，避免存储阻塞拖住业务健康检查。</summary>
    /// <param name="context">宿主检查上下文。</param><param name="cancellationToken">宿主取消令牌。</param>
    /// <returns>能否接受新的调度请求。</returns>
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var state = engine.ReadHealth().State;
        return Task.FromResult(state == "Ready" ? HealthCheckResult.Healthy(state) : HealthCheckResult.Unhealthy(state));
    }
}
