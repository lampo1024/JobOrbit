using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using JobOrbit;

namespace JobOrbit.AdminApi;

/// <summary>可选管理 API；宿主必须配置认证和授权策略。不会另起一个调度器。</summary>
public static class AdminEndpoints
{
    public static RouteGroupBuilder MapJobOrbitAdmin(this IEndpointRouteBuilder endpoints,
        string prefix = "/api/scheduler", string policy = "SchedulerAdmin", bool readOnly = false)
    {
        return MapProtectedApi(endpoints.MapGroup(prefix).RequireAuthorization(policy), readOnly);
    }

    /// <summary>在已经由宿主策略或内置会话保护的路由组下挂载接口，复用全部业务授权与审计。</summary>
    /// <param name="api">外层已完成认证的管理路由。</param><param name="readOnly">是否只开放只读请求。</param>
    /// <returns>已配置的路由组。</returns>
    internal static RouteGroupBuilder MapProtectedApi(RouteGroupBuilder api, bool readOnly)
    {
        api.AddEndpointFilter((ctx, next) => AdminSecurity.InvokeAsync(ctx, next, readOnly));
        api.MapOutbox();
        // 资源面板只读单个进程。切换视图由 /access 撤销订阅，不随作业变更重发整段曲线。
        var resources = new HostResourceMonitor();
        api.MapGet("/host-resources", (HttpContext http, SchedulerEngine engine) =>
        {
            if (Connection(http, engine) is { } subscription) subscription.HostResources = true;
            http.Response.Headers.CacheControl = "no-store";
            return resources.Window();
        });
        api.MapGet("/work-log", (JobOrbitWorkLog log) => log.Recent());
        api.MapGet("/inspection", (SchedulerEngine engine, CancellationToken ct) => engine.InspectScheduleAsync(ct));
        api.MapGet("/scheduler-health", (SchedulerEngine engine) => engine.ReadHealth());
        api.MapGet("/worker-capacity", async (HttpContext http, SchedulerEngine engine, CancellationToken ct) =>
        {
            // 先订阅再读取，打开页面期间完成的任务也会在下一帧归还工作槽。
            if (Connection(http, engine) is { } subscription) subscription.WorkerCapacity = true;
            var (snapshot, capacity) = await engine.WorkerCapacityAsync(null, ct);
            return new { snapshot, capacity, health = engine.ReadHealth() };
        });
        api.MapGet("/delayed-plans/counts", async (SchedulerEngine engine, CancellationToken ct) =>
            (await engine.GetSnapshotAsync(ct)).DelayedByJob);
        api.MapGet("/delayed-plans", async ([AsParameters] DelayedPlanQuery query, SchedulerEngine engine, HttpContext http, CancellationToken ct) =>
        {
            var subscription = Connection(http, engine);
            if (subscription == null) return await engine.DelayedPlansAsync(query, ct);
            var window = new LiveDelayedPlans(query);
            subscription.Plans = window;
            try { return await window.OpenAsync(engine, ct); }
            catch
            {
                if (subscription.Plans == window) subscription.Plans = null;
                throw;
            }
        });
        api.MapGet("/backfills", (string? before, SchedulerEngine engine, CancellationToken ct) => engine.BackfillsAsync(before, ct));
        api.MapGet("/nodes", async (HttpContext http, SchedulerEngine engine, ISchedulerStore store, CancellationToken ct) =>
        {
            var nodes = store is INodeDirectory directory ? await directory.ReadNodesAsync(ct) :
                store is MemorySchedulerStore ? [new SchedulerNode("local", Environment.MachineName, "Local", "Standalone", null, null, null)] :
                Array.Empty<SchedulerNode>();
            if (store is INodeDirectory && Connection(http, engine) is { } subscription)
                Interlocked.Exchange(ref subscription.Nodes, nodes);
            return nodes;
        });
        api.MapGet("/maintenance", (SchedulerEngine engine, CancellationToken ct) => engine.MaintenanceAsync(ct));
        // 表计数只在数据维护页按需读取，不随策略变动广播，也不要求第三方存储实现新接口。
        api.MapGet("/maintenance/tables", async (ISchedulerStore store, CancellationToken ct) =>
            store is IMaintenanceInventory inventory
                ? Results.Ok(await inventory.ReadInventoryAsync(ct)) : Results.NoContent());
        api.MapPost("/maintenance/policy", (MaintenanceCommand request, SchedulerEngine engine, CancellationToken ct) =>
            engine.ChangeMaintenanceAsync(request, ct));
        api.MapPost("/maintenance/preview", (MaintenanceRequest request, SchedulerEngine engine, CancellationToken ct) =>
            engine.PreviewMaintenanceAsync(request, ct));
        api.MapPost("/maintenance/clean/{id:guid}", (Guid id, SchedulerEngine engine, IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            // 仅在受理前检查客户端中断。一次性预览确认后由宿主托管本轮，刷新页面不能留下只处理一半的批次。
            ct.ThrowIfCancellationRequested();
            return engine.CleanAsync(id, lifetime.ApplicationStopping);
        });
        api.MapGet("/settings", (SchedulerEngine engine, CancellationToken ct) => engine.SettingsAsync(ct));
        api.MapPost("/settings", (SettingsCommand request, SchedulerEngine engine, CancellationToken ct) => engine.ChangeSettingsAsync(request, ct));
        api.MapGet("/groups", (SchedulerEngine engine, CancellationToken ct) => engine.GroupsAsync(ct));
        api.MapPost("/groups", (GroupCommand request, SchedulerEngine engine, CancellationToken ct) => engine.ChangeGroupAsync(request, ct));
        api.MapGet("/workflows", (SchedulerEngine engine, CancellationToken ct) => engine.WorkflowsAsync(ct));
        api.MapPost("/workflows", (WorkflowSave request, SchedulerEngine engine, CancellationToken ct) =>
            engine.SaveWorkflowAsync(request.Definition, request.Id, request.Version, ct));
        api.MapPost("/workflows/{id:guid}/control", (Guid id, WorkflowCommand request, SchedulerEngine engine, CancellationToken ct) =>
            engine.ControlWorkflowAsync(id, request.Action, request.RequestId, ct));
        // 先让权限过滤器完成前后两次核验，随后由 IResult 开始写入事件流。
        api.MapGet("/changes", (SchedulerEngine engine) =>
            new SchedulerChangeStream(engine, SchedulerAccess.Current!, readOnly, resources));
        api.MapGet("/access", (HttpContext http, SchedulerEngine engine) =>
        {
            // 切换页面会先读取权限，不再维护已离开的历史窗口。
            if (Connection(http, engine) is { } subscription)
            {
                subscription.HostResources = false;
                subscription.WorkerCapacity = false;
                subscription.Page = null;
                subscription.Plans = null;
                Interlocked.Exchange(ref subscription.Nodes, null);
                subscription.Analysis = null;
                subscription.PreviousAnalysis = null;
            }
            var access = SchedulerAccess.Current!;
            return new { access.Permissions, access.Global, supportsWorkerCapacity = access.Global && access.Allows("view") };
        });
        api.MapGet("/audit", async ([AsParameters] ManagementFilter filter, bool? operations, ISchedulerStore store, CancellationToken ct) =>
            store is IManagementHistory history ? await history.ReadManagementAsync(filter with
            {
                Revisions = false, OperationsOnly = operations == true
            }, ct) : []);
        api.MapGet("/triggers/{id:guid}/versions", (Guid id, SchedulerEngine engine, CancellationToken ct) => engine.TriggerRevisionsAsync(id, ct));
        api.MapGet("/jobs/{id:guid}/versions", (Guid id, long? beforeVersion, SchedulerEngine engine, CancellationToken ct) =>
            engine.RevisionsAsync(id, ct, beforeVersion));
        api.MapPost("/jobs/export", (JobSelection request, SchedulerEngine engine, CancellationToken ct) =>
            engine.ExportJobsAsync(request.Ids, ct));
        api.MapPost("/jobs/import-preview", (JobPackage package, SchedulerEngine engine, CancellationToken ct) =>
            engine.ImportJobsAsync(package, preview: true, ct));
        api.MapPost("/jobs/import", (JobPackage package, SchedulerEngine engine, CancellationToken ct) =>
            engine.ImportJobsAsync(package, preview: false, ct));
        api.MapPost("/jobs/{id:guid}/recover", (Guid id, long expectedVersion, SchedulerEngine engine, CancellationToken ct) =>
            engine.RecoverJobAsync(id, expectedVersion, ct));
        api.MapPost("/jobs/{id:guid}/restore", (Guid id, RestoreRequest request, SchedulerEngine engine, CancellationToken ct) =>
            engine.RestoreAsync(id, request.EntryId, request.ExpectedVersion, ct));
        // 所有运维操作都在现有授权组内，面板的写请求仍须通过只读和防伪校验。
        api.MapGet("/executions/overview", (string? timeZoneId, SchedulerEngine engine, HttpContext http, CancellationToken ct) =>
            ReadOverviewAsync(timeZoneId, engine, http, ct));
        api.MapGet("/executions/analysis", async (string? timeZoneId, SchedulerEngine engine, HttpContext http, CancellationToken ct) =>
            (await ReadOverviewAsync(timeZoneId, engine, http, ct)).Analysis);
        api.MapGet("/executions/volume", async (string timeZoneId, SchedulerEngine engine, CancellationToken ct) =>
            (await engine.OverviewAsync(timeZoneId, ct)).Volume);
        api.MapGet("/executions/page", async ([AsParameters] ExecutionQuery query, bool? compact, SchedulerEngine engine, HttpContext http, CancellationToken ct) =>
        {
            var page = await engine.QueryHistoryAsync(query, ct);
            if (Connection(http, engine) is { } subscription)
            {
                var window = new LiveExecutionPage(query.Normalize(), page);
                subscription.Page = window;
                http.Response.Headers["X-Scheduler-Window"] = window.Id.ToString();
            }
            return page with { Items = ForDisplay(page.Items, compact == true) };
        });
        api.MapPost("/executions/export", ([AsParameters] ExecutionQuery query, SchedulerEngine engine, CancellationToken ct) =>
            engine.ExportHistoryAsync(query, ct));
        api.MapPost("/executions/prune", (PruneRequest request, SchedulerEngine engine, CancellationToken ct) =>
            engine.PruneHistoryAsync(request.Days, request.Preview, ct, request.Category, request.Archive));
        api.MapGet("/space/baseline", async (ISchedulerStore store, CancellationToken ct) =>
        {
            var samples = store is IManagementHistory history ? await history.ReadManagementAsync(new(Action: "空间基线"), ct) : [];
            var latest = samples.FirstOrDefault()?.AtUtc;
            return new { atUtc = latest, items = samples.Where(s => s.AtUtc == latest).Select(s => System.Text.Json.JsonSerializer.Deserialize<StorageFootprint>(s.Reason!)) };
        });
        api.MapPost("/space/baseline", (SchedulerEngine engine, CancellationToken ct) => engine.SampleSpaceAsync(ct));
        api.MapGet("/space", async (ISchedulerStore store, CancellationToken ct) =>
            store is IHistoryMaintenance m ? await m.SpaceAsync(ct) : []);
        api.MapGet("/archive/{id:guid}", async (Guid id, ISchedulerStore store, CancellationToken ct) =>
        {
            if (store is not IHistoryMaintenance m || await m.ArchivedAsync(id, ct) is not { } row) return Results.NotFound();
            return Results.Ok(ForDisplay(row));
        });
        // 旧客户端仍接收可补跑的时间数组，新客户端可单独查看未来计划和超量区间。
        api.MapPost("/jobs/{id:guid}/preview-backfill", async (Guid id, SlotRange range, bool? summary, SchedulerEngine engine, CancellationToken ct) =>
            summary == true
                ? Results.Ok(await engine.PreviewBackfillRangeAsync(id, range, ct))
                : Results.Ok(await engine.PreviewBackfillAsync(id, range, ct)));
        api.MapPost("/executions/{id:guid}/review", (Guid id, ReviewRequest request, SchedulerEngine engine, CancellationToken ct) =>
            engine.ReviewAsync(id, request.State, request.Note, request.Version, ct));
        api.MapPost("/jobs/{id:guid}/run-plan", (Guid id, RunPlan plan, SchedulerEngine engine, CancellationToken ct) =>
            engine.RunPlanAsync(id, plan, ct));
        api.MapGet("/jobs/statistics", (DateTimeOffset? fromUtc, DateTimeOffset? toUtc, SchedulerEngine engine, CancellationToken ct) =>
            engine.StatisticsAsync(fromUtc, toUtc, ct));
        api.MapGet("/triggers", async (SchedulerEngine engine, CancellationToken ct) => (await engine.RuleIndexAsync(ct)).Select(VisibleTrigger).ToArray());
        api.MapPost("/jobs/batch-run", (BatchRun batch, SchedulerEngine engine, CancellationToken ct) =>
            engine.RunBatchAsync(batch, ct));
        api.MapPost("/jobs/batch-status", (BatchStatusRequest request, SchedulerEngine engine, CancellationToken ct) =>
            engine.SetJobStatusesAsync(request.Ids, request.Status, ct));
        api.MapGet("/alerts", async (Guid? jobId, string? reason, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, bool? acknowledged,
            ISchedulerStore store, CancellationToken ct) =>
        {
            var rows = store is IManagementHistory history ? await history.ReadManagementAsync(
                new(Target: jobId, Action: "告警", FromUtc: fromUtc, ToUtc: toUtc, ReasonContains: reason, Acknowledged: acknowledged), ct) : [];
            return rows.Select(e => new { e.Id, e.Acknowledged, alert = System.Text.Json.JsonSerializer.Deserialize<SchedulerAlert>(e.Reason!) });
        });
        api.MapPost("/alerts/{id:guid}/acknowledge", async (Guid id, ISchedulerStore store, CancellationToken ct) =>
        {
            if (store is not IManagementHistory history || (await history.ReadManagementAsync(new(EntryId: id, Action: "告警"), ct)).Length != 1)
                throw new SchedulerValidationException("告警记录不存在。");
            // 权限过滤器成功完成二次核验后追加确认记录，保留确认人和原始事件。
            return true;
        });
        api.MapPost("/channels/status", (ChannelStatus input, SchedulerEngine engine, CancellationToken ct) =>
            engine.SetChannelAsync(input.Name, input.Enabled, ct));
        api.MapPost("/channels/test", async (ChannelTest input, SchedulerAlerts alerts, CancellationToken ct) =>
        {
            await alerts.TestChannelAsync(input.Name, ct);
            return Results.Ok(true);
        });
        api.MapGet("/operations", async (SchedulerEngine engine, SchedulerAlerts alerts, SchedulerOptions options,
            ISchedulerStore store, CancellationToken ct) =>
        {
            var (settings, maintenance) = await engine.OperationsPolicyAsync(ct);
            // 兼容仍读取旧运维接口的面板，在线策略生效后不能继续显示启动时的保留天数。
            var retention = maintenance == null ? options.Retention : maintenance.Enabled
                ? new Dictionary<HistoryCategory, int>
                {
                    [HistoryCategory.Success] = maintenance.Success, [HistoryCategory.Failure] = maintenance.Failure,
                    [HistoryCategory.Other] = maintenance.Other, [HistoryCategory.DeadLetter] = maintenance.DeadLetter,
                    [HistoryCategory.Logs] = maintenance.Logs, [HistoryCategory.Audit] = maintenance.Audit,
                    [HistoryCategory.Alerts] = maintenance.Alerts, [HistoryCategory.ArchiveCopies] = maintenance.ArchiveCopies,
                    [HistoryCategory.OperationLogs] = maintenance.OperationLogs, [HistoryCategory.SpaceSamples] = maintenance.SpaceSamples,
                    [HistoryCategory.EventReceipts] = maintenance.EventReceipts, [HistoryCategory.WorkflowRuns] = maintenance.WorkflowRuns
                } : new Dictionary<HistoryCategory, int>();
            return new
            {
                settings.SettingsVersion,
                settings.NotificationsEnabled,
                node = SchedulerAccess.Current!.Global ? (store as ISchedulerOwnership)?.Owner : null,
                historyRetentionDays = maintenance == null ? options.HistoryRetentionDays : 0,
                retention,
                maintenanceIntervalHours = maintenance?.IntervalHours ?? options.MaintenanceIntervalHours,
                archiveHistory = maintenance?.Archive ?? options.ArchiveHistory,
                settings.PauseAfterFailures,
                settings.AlertAfterFailures,
                settings.AlertCooldownMinutes,
                settings.SlowExecutionSeconds,
                webhookEnabled = !string.IsNullOrWhiteSpace(options.AlertWebhook),
                channels = options.Channels.Select(c => new { c.Name, c.Kind, enabled = c.Available, managed = c.Enabled }),
                options.QuietStart,
                options.QuietEnd,
                options.AlertTimeZone,
                settings.AlertQueueThreshold,
                settings.AlertDelaySeconds,
                options.AlertNoSuccessMinutes,
                alerts = !SchedulerAccess.Current!.Global ? [] : store is IManagementHistory history ?
                    (await history.ReadManagementAsync(new(Action: "告警"), ct)).Select(e => System.Text.Json.JsonSerializer.Deserialize<SchedulerAlert>(e.Reason!)!).ToArray()
                    : alerts.Recent
            };
        });
        api.MapPost("/http/test", (HttpTestRequest request, HttpContext context, CancellationToken ct) =>
        {
            var handler = context.RequestServices.GetService(typeof(HttpJob)) as HttpJob
                ?? throw new SchedulerValidationException("宿主未启用 HTTP 处理器。");
            return handler.TestAsync(request.PayloadJson, request.Key, ct);
        });
        api.MapGet("/handlers", (JobRegistry registry) => registry.SelectableKeys);
        api.MapGet("/jobs/directory", async (Guid? after, SchedulerEngine engine, CancellationToken ct) =>
        {
            var page = await engine.JobDirectoryAsync(after, ct);
            return new
            {
                page.Next,
                Items = page.Items.Select(j => j with { Definition = j.Definition with
                {
                    PayloadJson = SchedulerAccess.Current!.Allows("edit") && j.Definition.HandlerKey != "http" ?
                        ExecutionRedaction.Parameters(j.Definition.PayloadJson) : null
                }}).ToArray()
            };
        });
        api.MapGet("/triggers/directory", async (Guid? after, SchedulerEngine engine, CancellationToken ct) =>
        {
            var page = await engine.TriggerDirectoryAsync(after, ct);
            return new { page.Next, Items = page.Items.Select(VisibleTrigger).ToArray() };
        });
        api.MapGet("/jobs", async (IScheduler s, CancellationToken ct) =>
            (await s.ListJobsAsync(ct)).Select(j => j with
            {
                Definition = j.Definition with
                {
                    PayloadJson = SchedulerAccess.Current!.Allows("edit") && j.Definition.HandlerKey != "http" ?
                    ExecutionRedaction.Parameters(j.Definition.PayloadJson) : null
                }
            }).ToArray());
        // 原始参数只能在主动打开编辑或复制时读取，避免进入长期缓存的列表和执行快照。
        api.MapGet("/jobs/{id:guid}/configuration", (Guid id, SchedulerEngine engine, CancellationToken ct) =>
            engine.ReadJobAsync(id, ct));
        api.MapPost("/jobs", (RegisterRequest request, SchedulerEngine engine, CancellationToken ct) =>
            engine.RegisterWithRulesAsync(request.Definition, request.Trigger, request.CopyFrom, ct));
        api.MapPut("/jobs/{id:guid}", (Guid id, JobDefinition d, long expectedVersion, SchedulerEngine s, CancellationToken ct) => s.UpdateJobCheckedAsync(id, d, expectedVersion, ct));
        api.MapPut("/jobs/{id:guid}/status", (Guid id, JobStatusRequest r, IScheduler s, CancellationToken ct) => s.SetJobStatusAsync(id, r.Status, ct));
        api.MapDelete("/jobs/{id:guid}", (Guid id, IScheduler s, CancellationToken ct) => s.SetJobStatusAsync(id, JobStatus.Deleted, ct));
        api.MapGet("/jobs/{id:guid}/triggers", async (Guid id, IScheduler s, CancellationToken ct) => (await s.ListTriggersAsync(id, ct)).Select(VisibleTrigger).ToArray());
        // 预览是无副作用的查询，沿用授权组和宿主时钟，允许只读面板核对计划。
        api.MapGet("/triggers/cron-preview", (string cron, string timeZoneId, DateTimeOffset? startAtUtc, string? limits, TimeProvider clock) =>
        {
            try
            {
                var d = limits == null ? null : System.Text.Json.JsonSerializer.Deserialize<TriggerDefinition>(limits, System.Text.Json.JsonSerializerOptions.Web);
                return CronPreview.GetNextFive(cron, timeZoneId, clock.GetUtcNow(), startAtUtc, d);
            }
            catch (System.Text.Json.JsonException) { throw new SchedulerValidationException("日历设置无效。"); }
        });
        api.MapGet("/calendar", (DateTimeOffset from, DateTimeOffset to, Guid? jobId, SchedulerEngine s, CancellationToken ct) =>
            s.CalendarAsync(from, to, jobId, null, ct));
        api.MapPost("/triggers/check", (ConflictQuery draft, SchedulerEngine s, TimeProvider clock, CancellationToken ct) =>
            s.CalendarAsync(clock.GetUtcNow(), clock.GetUtcNow().AddDays(7), draft.JobId, draft, ct));
        api.MapPost("/triggers/{id:guid}/suspend", (Guid id, SuspendRequest request, SchedulerEngine s, CancellationToken ct) =>
            s.SuspendUntilAsync(id, request.Until, ct));
        api.MapPost("/jobs/{id:guid}/triggers", (Guid id, TriggerDefinition d, IScheduler s, CancellationToken ct) => s.AddTriggerAsync(id, d, ct));
        api.MapPut("/triggers/{id:guid}", (Guid id, TriggerDefinition d, long generation, SchedulerEngine s, CancellationToken ct) => s.UpdateTriggerCheckedAsync(id, d, generation, ct));
        api.MapPut("/triggers/{id:guid}/status", (Guid id, TriggerStatusRequest r, IScheduler s, CancellationToken ct) => s.SetTriggerStatusAsync(id, r.Status, ct));
        api.MapDelete("/triggers/{id:guid}", (Guid id, IScheduler s, CancellationToken ct) => s.SetTriggerStatusAsync(id, TriggerStatus.Deleted, ct));
        api.MapPost("/jobs/{id:guid}/run", async (Guid id, RunRequest r, IScheduler s, CancellationToken ct) => new { executionId = await s.TriggerNowAsync(id, r.RequestId, ct) });
        // 使用独立路由，避免旧服务端忽略延迟字段并立即执行。
        api.MapPost("/jobs/{id:guid}/run-after", async (Guid id, DelayedRunRequest r, IScheduler s, CancellationToken ct) =>
            new { executionId = await s.TriggerAfterAsync(id, TimeSpan.FromSeconds(r.DelaySeconds), r.RequestId, r.PayloadJson, ct) });
        api.MapPost("/http/run-after", async (HttpReservationRequest r, SchedulerEngine s, CancellationToken ct) =>
            new { executionId = await s.TriggerHttpAfterAsync(TimeSpan.FromSeconds(r.DelaySeconds), r.PayloadJson, r.RequestId, r.Name, ct) });
        api.MapPost("/events", (EventRequest r, IScheduler s, CancellationToken ct) => s.PublishEventAsync(r.EventKey, r.EventId, ct));
        api.MapGet("/executions/{id:guid}", async (Guid id, IScheduler s, CancellationToken ct) =>
        {
            var execution = await s.GetExecutionAsync(id, ct);
            return execution is null ? Results.NotFound() : Results.Ok(ForDisplay(execution));
        });
        api.MapPost("/delayed-plans/{id:guid}/change", (Guid id, ReservationCommand request, SchedulerEngine engine, CancellationToken ct) =>
            engine.ChangeReservationAsync(id, request, ct));
        api.MapPost("/executions/{id:guid}/cancel", async (Guid id, IScheduler s, CancellationToken ct) =>
            ForDisplay(await s.CancelExecutionAsync(id, ct)));
        api.MapGet("/executions", async (Guid? jobId, int? limit, bool? compact, IScheduler s, CancellationToken ct) =>
        {
            if (SchedulerAccess.Current is { Global: false })
            {
                var page = await ((SchedulerEngine)s).QueryHistoryAsync(new(JobId: jobId, PageSize: Math.Clamp(limit ?? 100, 1, 100)), ct);
                return ForDisplay(page.Items, compact == true);
            }
            var records = await s.GetHistoryAsync(jobId, limit ?? 100, ct);
            return ForDisplay(records, compact == true);
        });
        api.MapGet("/snapshot", (IScheduler s, CancellationToken ct) => s.GetSnapshotAsync(ct));
        return api;
    }

    // 首屏、手动刷新与重新激活共用该入口，快照读取期间到达的事件由前端按版本合并。
    private static async Task<OverviewData> ReadOverviewAsync(string? timeZoneId, SchedulerEngine engine, HttpContext http, CancellationToken ct)
    {
        var zone = timeZoneId ?? "UTC";
        var connection = Connection(http, engine);
        if (connection != null)
        {
            connection.PreviousAnalysis = null;
            connection.Analysis = zone;
        }
        try
        {
            var data = await engine.OverviewAsync(zone, ct);
            if (connection != null && connection.Analysis == zone) connection.PreviousAnalysis = data.Analysis;
            http.Response.Headers["X-Overview-Cache"] = data.CacheHit ? "hit" : "miss";
            http.Response.Headers.CacheControl = "no-store";
            return data;
        }
        catch
        {
            if (connection != null && connection.Analysis == zone) connection.Analysis = null;
            throw;
        }
    }

    // 仅把现有查询关联到建立事件流的同权限账号，不从请求接收任何授权范围。
    private static SchedulerChanges.Subscription? Connection(HttpContext http, SchedulerEngine engine) =>
        Guid.TryParse(http.Request.Headers["X-Scheduler-Stream"], out var id)
            ? engine.Changes.Find(id, SchedulerAccess.Current!) : null;

    /// <summary>推送和管理查询共用触发器配置的权限裁剪。</summary>
    /// <param name="row">触发器记录。</param><returns>允许展示的字段。</returns>
    internal static TriggerRecord VisibleTrigger(TriggerRecord row) => SchedulerAccess.Current!.Allows("edit") ? row :
        row with { Definition = row.Definition with { CustomConfigJson = null } };

    // 旧快照可能仍有明文请求模板。无论列表、详情或取消响应，HTTP 执行一律只展示脱敏后的请求副本。
    /// <summary>清除执行快照中的原始模板，保留已脱敏的日志和结果。</summary>
    /// <param name="row">执行快照。</param><returns>安全的详情。</returns>
    internal static ExecutionRecord ForDisplay(ExecutionRecord row)
    {
        var fact = ExecutionFact.From(row);
        return row with
        {
            Snapshot = row.Snapshot with { PayloadJson = null },
            Attempts = row.Attempts.IsDefaultOrEmpty || SchedulerAccess.Current?.Allows("audit") == true
                ? row.Attempts : [.. row.Attempts.Select(a => a with { StackTrace = null })],
            FailureKind = fact.Cause, WorkMs = fact.WorkMs, RetryWorkMs = fact.RetryMs
        };
    }

    /// <summary>分页和推送补位均使用同一投影，避免重复发送报告。</summary>
    /// <param name="records">执行行。</param><param name="compact">是否移除报告。</param>
    /// <returns>可显示的执行行。</returns>
    internal static ExecutionRecord[] ForDisplay(IReadOnlyList<ExecutionRecord> records, bool compact) =>
        records.Select(row => compact ? ForDisplay(row) with
        {
            LastOutcome = row.Attempts.IsDefaultOrEmpty ? null : row.Attempts[^1].Outcome,
            Attempts = [],
            LiveReport = null
        } : ForDisplay(row)).ToArray();
}

/// <summary>清理默认只预估，必须显式指定正式执行。</summary>
public sealed record PruneRequest(int Days, bool Preview = true, HistoryCategory Category = HistoryCategory.All, bool Archive = false);
/// <summary>从任务列表提交的批量状态变更。</summary>
public sealed record BatchStatusRequest(Guid[] Ids, JobStatus Status);
/// <summary>导出只接受任务标识，实际配置由调度器按分组授权读取。</summary>
public sealed record JobSelection(Guid[] Ids);
/// <summary>受宿主服务地址限制的单次 HTTP 测试。</summary>
public sealed record HttpTestRequest(string PayloadJson, string? Key = null);

/// <summary>死信处置携带旧版本，避免多人提交时静默覆盖。</summary>
public sealed record ReviewRequest(string State, string Note, long Version);

/// <summary>回滚时核验当前任务版本，拒绝陈旧表单。</summary>
public sealed record RestoreRequest(Guid EntryId, long ExpectedVersion);
/// <summary>明确恢复时间的暂停操作。</summary>
public sealed record SuspendRequest(DateTimeOffset Until);
/// <summary>流程配置提交时携带旧版本，避免覆盖并发编辑。</summary>
public sealed record WorkflowSave(WorkflowDefinition Definition, Guid? Id = null, long Version = 0);
/// <summary>启动流程和重试时使用稳定请求标识。</summary>
public sealed record WorkflowCommand(string Action, Guid RequestId);
public sealed record RegisterRequest(JobDefinition Definition, TriggerDefinition? Trigger, Guid? CopyFrom = null);
public sealed record JobStatusRequest(JobStatus Status);
public sealed record TriggerStatusRequest(TriggerStatus Status);
public sealed record RunRequest(Guid? RequestId);
/// <summary>管理端将不同时间单位折算成整秒，交由 IScheduler 按服务端时间受理。</summary>
public sealed record DelayedRunRequest(int DelaySeconds, Guid? RequestId = null, string? PayloadJson = null);
/// <summary>独立 HTTP 预约由调度器选择内置处理器，调用方只提供本次请求和计划信息。</summary>
public sealed record HttpReservationRequest(int DelaySeconds, Guid RequestId, string PayloadJson, string? Name = null);
/// <summary>仅引用渠道名称，测试接口不接收任意目标。</summary>
public sealed record ChannelTest(string Name);
/// <summary>仅改变已授权渠道的工作状态，不接受任意地址或凭据。</summary>
public sealed record ChannelStatus(string Name, bool Enabled);
public sealed record EventRequest(string EventKey, Guid EventId);
