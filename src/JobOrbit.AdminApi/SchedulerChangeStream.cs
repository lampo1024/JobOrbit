using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace JobOrbit.AdminApi;

/// <summary>
/// 管理面板的单向事件流。复用 AdminSecurity 的授权范围和查询接口的字段裁剪。
/// 每次重连都重新订阅，浏览器收到 ready 后按当前页面和筛选条件补读。
/// </summary>
internal sealed class SchedulerChangeStream(SchedulerEngine engine, SchedulerAccess access, bool readOnly,
    HostResourceMonitor resources) : IResult
{
    // 游标跟随单条 SSE 连接，避免列表合并、网络重连或切页时丢失快速任务的中间阶段。
    private long _logCursor = -1;

    private async ValueTask<ExecutionLogWindow?> ReadLogAsync(CancellationToken ct, bool reset = false)
    {
        var log = await engine.ReadExecutionLogAsync(reset ? -1 : _logCursor, ct);
        _logCursor = log.Cursor;
        return log.Window;
    }

    /// <summary>连接保持期间只等待引擎通知，空闲时发送 SSE 注释以防代理回收连接。</summary>
    /// <param name="httpContext">已通过宿主策略和管理授权的请求。</param>
    /// <returns>客户端断开、权限变化或应用停止时结束的异步任务。</returns>
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        var lifetime = httpContext.RequestServices.GetRequiredService<IHostApplicationLifetime>();
        using var lifetimeToken = CancellationTokenSource.CreateLinkedTokenSource(
            httpContext.RequestAborted, lifetime.ApplicationStopping);
        var ct = lifetimeToken.Token;
        var response = httpContext.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-store, no-transform";
        response.Headers["X-Accel-Buffering"] = "no";
        httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        var json = new JsonSerializerOptions(httpContext.RequestServices.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions)
        {
            // 每帧只有一条 data 行，禁止宿主的缩进配置把 JSON 切断。
            WriteIndented = false
        };
        using var subscription = engine.Changes.Subscribe(access);
        // 与保活共用一个计时器。资源帧不进入业务变更队列，名册核对和概览计算仍按 20 秒节奏。
        var interval = access.Global ? HostResourceMonitor.IntervalSeconds : 20;
        var elapsed = 0;
        using var heartbeat = new PeriodicTimer(TimeSpan.FromSeconds(interval));
        var clock = httpContext.RequestServices.GetRequiredService<TimeProvider>();
        var minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        try
        {
            // 先订阅再读取基线。读取期间的变更仍会唤醒订阅，已包含在基线中的事件由游标去重。
            if (!await AdminSecurity.IsCurrentAsync(httpContext, access, readOnly))
            {
                await WriteAsync(response, "event: revoked\ndata: {}\n\n", ct);
                return;
            }
            using (SchedulerAccess.Enter(access))
            {
                var ready = JsonSerializer.Serialize(new { streamId = subscription.Id, executionLog = await ReadLogAsync(ct) }, json);
                if (!await AdminSecurity.IsCurrentAsync(httpContext, access, readOnly))
                {
                    await WriteAsync(response, "event: revoked\ndata: {}\n\n", ct);
                    return;
                }
                await WriteAsync(response, "retry: 3000\nevent: ready\ndata: " + ready + "\n\n", ct);
            }
            var tick = heartbeat.WaitForNextTickAsync(ct).AsTask();
            var pending = subscription.ReadAsync(ct);
            while (!ct.IsCancellationRequested)
            {
                var idle = await Task.WhenAny(tick, pending) == tick;
                if (idle)
                {
                    if (!await tick) break;
                    tick = heartbeat.WaitForNextTickAsync(ct).AsTask();
                    if (access.Global && subscription.HostResources)
                    {
                        if (!await AdminSecurity.IsCurrentAsync(httpContext, access, readOnly))
                        {
                            await WriteAsync(response, "event: revoked\ndata: {}\n\n", ct);
                            return;
                        }
                        var sample = resources.Read();
                        if (subscription.WorkerCapacity) sample = sample with { Health = engine.ReadHealth() };
                        var frame = JsonSerializer.Serialize(sample, json);
                        if (!await AdminSecurity.IsCurrentAsync(httpContext, access, readOnly))
                        {
                            await WriteAsync(response, "event: revoked\ndata: {}\n\n", ct);
                            return;
                        }
                        if (subscription.HostResources)
                            await WriteAsync(response, $"event: host-resource\ndata: {frame}\n\n", ct);
                    }
                    elapsed += interval;
                    if (elapsed < 20) continue;
                    elapsed = 0;
                    // 空闲期间依托现有心跳推进空时间段，不触发历史查询或数据刷新。
                    var current = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
                    await WriteAsync(response, current == minute ? ": keep-alive\n\n"
                        : $"event: minute\ndata: {current * 60000}\n\n", ct);
                    minute = current;
                    if (httpContext.Features.Get<ISchedulerAccessProvider>() == null &&
                        subscription.Analysis == null && subscription.Page?.IsBacklog != true &&
                        Volatile.Read(ref subscription.Nodes) == null) continue;
                }

                var batch = idle ? new SchedulerChanges.Batch() : await pending;
                if (!idle) pending = subscription.ReadAsync(ct);
                if (!await AdminSecurity.IsCurrentAsync(httpContext, access, readOnly))
                {
                    await WriteAsync(response, "event: revoked\ndata: {}\n\n", ct);
                    return;
                }
                // 端点过滤器作用域在 IResult 执行前已释放，每批恢复权限和宿主自定义的脱敏字段。
                using var scope = SchedulerAccess.Enter(access);
                using var mask = ExecutionRedaction.Enter(httpContext.RequestServices.GetRequiredService<SchedulerOptions>().SensitiveFields);
                object? nodes = null;
                if (idle && access.Global && Volatile.Read(ref subscription.Nodes) is { } previous &&
                    httpContext.RequestServices.GetRequiredService<ISchedulerStore>() is INodeDirectory directory)
                {
                    var current = await directory.ReadNodesAsync(ct);
                    // 读取时若用户已刷新或切页，旧请求不能覆盖新的订阅基线。
                    if (Interlocked.CompareExchange(ref subscription.Nodes, current, previous) == previous)
                    {
                        var old = previous.ToDictionary(x => x.Id);
                        var items = current.Where(row => !old.Remove(row.Id, out var prior) || row != prior).ToArray();
                        if (items.Length != 0 || old.Count != 0) nodes = new { items, removed = old.Keys.ToArray() };
                    }
                }
                // 独立事件复用同一条 SSE 连接，避免整轮结束时分页窗口重建吞掉最后一次进度。
                if (batch.MaintenanceProgress is { } progress)
                {
                    var payload = JsonSerializer.Serialize(progress, json);
                    if (!await AdminSecurity.IsCurrentAsync(httpContext, access, readOnly))
                    {
                        await WriteAsync(response, "event: revoked\ndata: {}\n\n", ct);
                        return;
                    }
                    await WriteAsync(response, $"event: maintenance-progress\ndata: {payload}\n\n", ct);
                    if (batch.Count == 0 && !batch.Reset && nodes == null) continue;
                }
                var delta = await ProjectAsync(subscription, batch, nodes, ct);
                if (delta == null) continue;
                var data = JsonSerializer.Serialize(delta, json);
                if (!await AdminSecurity.IsCurrentAsync(httpContext, access, readOnly))
                {
                    await WriteAsync(response, "event: revoked\ndata: {}\n\n", ct);
                    return;
                }
                await WriteAsync(response, $"event: change\ndata: {data}\n\n", ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (IOException) when (httpContext.RequestAborted.IsCancellationRequested) { }
        finally { await lifetimeToken.CancelAsync(); }
    }

    /// <summary>按主键发送已变更的数据。只从内存补充正在运行的报告和指标，不再让浏览器逐项回查。</summary>
    /// <param name="subscription">当前连接及其已授权的历史窗口。</param>
    /// <param name="batch">本次合并后的变更集。</param><param name="nodes">仅节点页面订阅的名册增量。</param>
    /// <param name="ct">连接取消令牌。</param>
    /// <returns>面板可直接应用的增量。</returns>
    private async Task<object?> ProjectAsync(SchedulerChanges.Subscription subscription, SchedulerChanges.Batch batch, object? nodes, CancellationToken ct)
    {
        if (batch.Reset) return new { reset = true, executionLog = await ReadLogAsync(ct, reset: true) };
        var live = batch.Journals.Count == 0 ? [] : await engine.LiveReportsAsync(batch.Journals, ct);
        var reports = live.ToDictionary(x => x.Id);
        var executions = batch.Executions.Values.Select(change =>
        {
            var record = change.Row;
            if (reports.TryGetValue(record.Id, out var report) && report.Version == record.Version)
                record = report;
            return new { row = AdminEndpoints.ForDisplay(record), change.Before };
        }).ToArray();
        AnalysisSummary? analysis = null;
        // 调整延迟阈值可能立即改变等待超期的成员，即使期间没有新的任务执行。
        var backlogChanged = batch.LimitsChanged || batch.Jobs.Count != 0 || batch.Count == 0;
        if (subscription.Analysis is { } zone && (executions.Length != 0 || backlogChanged))
        {
            var previous = subscription.PreviousAnalysis;
            var summary = (await engine.OverviewAsync(zone, ct)).Analysis;
            if (previous != null && previous.Id != summary.Id)
                return new { reset = true, executionLog = await ReadLogAsync(ct, reset: true) };
            if (previous == null || previous.Queue != summary.Queue || summary.Queue.Waiting > 0 ||
                previous.Costs != summary.Costs || previous.Slow.FromUtc != summary.Slow.FromUtc)
            {
                // 缓存对象被同权限的多个面板共享，按各连接上一次收到的版本计算慢任务变化。
                var old = previous?.Slow.Items.ToDictionary(x => x.JobId) ?? [];
                var items = summary.Slow.Items.Where(item => !old.Remove(item.JobId, out var prior) || prior != item).ToArray();
                analysis = summary with { Slow = summary.Slow with { Items = items, Removed = old.Keys.ToArray() } };
                subscription.PreviousAnalysis = summary;
            }
        }
        var history = subscription.Page is { } page && (executions.Length != 0 || page.IsBacklog && backlogChanged)
            ? await page.ApplyAsync(engine, batch.Executions.Values, ct) : null;
        var plans = subscription.Plans is { } window ? await window.ApplyAsync(engine, ct) : null;
        if (batch.Count == 0 && analysis == null && history == null && nodes == null && plans == null) return null;
        SchedulerSnapshot? snapshot = null;
        WorkerCapacity? capacity = null;
        if (access.Global && subscription.WorkerCapacity && (batch.LimitsChanged || executions.Length != 0))
        {
            // 只投影合并批次触及的分组，释放最后一个槽时也发送零值，不让客户端保留旧占用。
            var names = batch.Executions.Values.Select(x => x.Row.Snapshot.Group).Distinct(StringComparer.Ordinal).ToArray();
            (snapshot, capacity) = await engine.WorkerCapacityAsync(names, ct);
        }
        else if (batch.LimitsChanged || executions.Length + batch.Jobs.Count + batch.Triggers.Count > 0)
            snapshot = await engine.GetSnapshotAsync(ct);
        return new
        {
            schedulerHealth = access.Global && (snapshot != null || batch.HealthChanged) ? engine.ReadHealth() : null,
            snapshot, capacity, analysis, batch.Groups, batch.Settings, batch.Operations, batch.Maintenance, nodes, plans,
            delayedCounts = snapshot == null ? null : batch.Executions.Values
                .Where(e => e.Before == ExecutionStatus.Delayed || e.Row.Status == ExecutionStatus.Delayed)
                .Select(e => e.Row.JobId).Distinct().ToDictionary(id => id, id => snapshot.DelayedByJob.GetValueOrDefault(id)),
            // 配置编辑时单独读取，推送不携带任务模板或受保护的版本原件。
            jobs = batch.Jobs.Values.Select(j => j with { Definition = j.Definition with { PayloadJson = null } }),
            triggers = batch.Triggers.Values.Select(AdminEndpoints.VisibleTrigger),
            workflows = batch.Workflows.Values.Select(SchedulerEngine.PublicFlow),
            executions,
            executionLog = batch.ExecutionLogResized || batch.Executions.Count + batch.Journals.Count > 0
                ? await ReadLogAsync(ct, batch.ExecutionLogResized) : null,
            backfills = batch.Executions.Values.Select(e => BackfillItem.From(e.Row)).OfType<BackfillItem>(),
            reports = live.Where(e => !batch.Executions.ContainsKey(e.Id))
                .Select(e => new { e.Id, e.Version, e.LiveReport }),
            history = history == null ? null : history with { Fill = AdminEndpoints.ForDisplay(history.Fill, true) },
            audit = access.Allows("audit") ? batch.Entries : [],
            alerts = batch.Entries.Where(e => e.Action == "告警" && e.Reason != null)
                .Select(e => new { e.Id, e.Acknowledged, alert = JsonSerializer.Deserialize<SchedulerAlert>(e.Reason!) }),
            acknowledged = batch.Entries.Where(e => e.Action == "告警确认" && e.Success && e.Target.HasValue)
                .Select(e => e.Target)
        };
    }

    // 主动冲刷缓冲区，否则低频任务的首条通知可能一直等到下一次写入。
    private static async Task WriteAsync(HttpResponse response, string frame, CancellationToken ct)
    {
        await response.WriteAsync(frame, ct);
        await response.Body.FlushAsync(ct);
    }
}
