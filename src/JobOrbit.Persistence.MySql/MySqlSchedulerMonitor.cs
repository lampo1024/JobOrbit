using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace JobOrbit.Persistence.MySql;

/// <summary>独立监控进程的采样结果，区分锁释放、循环停滞和数据库不可用。</summary>
public sealed record OwnerHealth(string Status, string? Node = null, long? Epoch = null, DateTimeOffset? HeartbeatUtc = null);

/// <summary>注册在独立宿主的只读监控服务。无需启动调度器，故障和恢复都经宿主通知器发送。</summary>
public sealed class MySqlSchedulerMonitor(string connectionString, TimeSpan timeout,
    IEnumerable<ISchedulerAlertSink> sinks, ILogger<MySqlSchedulerMonitor> logger) : BackgroundService
{
    /// <summary>以数据库时间计算心跳年龄，避免两台机器之间的时钟偏差。</summary>
    /// <param name="ct">取消采样。</param><returns>监控状态，不含数据库异常原文。</returns>
    public async Task<OwnerHealth> ProbeAsync(CancellationToken ct)
    {
        try
        {
            await using var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync(ct);
            using var cmd = new MySqlCommand("""
                SELECT node_name,epoch,heartbeat_utc,
                COALESCE(IS_USED_LOCK(CONCAT('es:',LEFT(SHA2(DATABASE(),256),60)))=session_id,0),
                TIMESTAMPDIFF(SECOND,heartbeat_utc,UTC_TIMESTAMP(6)) FROM es_owner WHERE slot=1
                """, connection) { CommandTimeout = 5 };
            await using var row = await cmd.ExecuteReaderAsync(ct);
            if (!await row.ReadAsync(ct)) return new("调度器离线");
            var state = !row.GetBoolean(3) ? "调度器离线" : row.IsDBNull(2) ? "未启用心跳" :
                row.GetInt64(4) >= timeout.TotalSeconds ? "调度循环心跳超时" : "正常";
            return new(state, row.GetString(0), row.GetInt64(1),
                row.IsDBNull(2) ? null : new DateTimeOffset(DateTime.SpecifyKind(row.GetDateTime(2), DateTimeKind.Utc)));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is MySqlException or TimeoutException or System.IO.IOException)
        { return new("数据库连接或查询异常"); }
    }

    /// <summary>状态变化时通知，持续异常每五分钟提醒，数据库故障时仍然可以发送。</summary>
    /// <param name="stoppingToken">宿主停止信号。</param><returns>监控循环。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var previous = "正常";
        var last = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            // 监控探针故障只影响监控本身，不能终止与其共用宿主的业务服务。
            OwnerHealth sample;
            try { sample = await ProbeAsync(stoppingToken); }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("JobOrbit 监控探针异常 {ErrorType}，下轮重新采样", ex.GetType().Name);
                sample = new("监控探针异常");
            }
            var now = DateTimeOffset.UtcNow;
            if (previous != sample.Status || sample.Status != "正常" && now - last >= TimeSpan.FromMinutes(5))
            {
                var reason = sample.Status == "正常" ? previous + " · 已恢复" : sample.Status;
                var alert = new SchedulerAlert(Guid.Empty, "scheduler", Guid.NewGuid(), reason, 0, now);
                logger.LogInformation("调度监测 {Status}，节点 {Node}，世代 {Epoch}", reason, sample.Node, sample.Epoch);
                await Task.WhenAll(sinks.Select(async sink =>
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    limit.CancelAfter(TimeSpan.FromSeconds(10));
                    try { await sink.SendAsync(alert, limit.Token).WaitAsync(limit.Token); }
                    catch (Exception) when (!stoppingToken.IsCancellationRequested) { logger.LogWarning("监控通知发送失败"); }
                }));
                previous = sample.Status;
                last = now;
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
