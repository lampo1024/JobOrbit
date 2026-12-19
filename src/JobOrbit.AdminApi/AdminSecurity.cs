using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;

namespace JobOrbit.AdminApi;

/// <summary>宿主可接入实时账号服务，在每个管理请求执行前后重新读取授权。</summary>
public interface ISchedulerAccessProvider
{
    /// <summary>按当前请求读取账号和分组，停用账号返回空。</summary>
    /// <param name="context">宿主认证后的请求。</param><returns>最新授权。</returns>
    ValueTask<SchedulerAccess?> GetAsync(HttpContext context);
}

/// <summary>在宿主授权策略之上约束分组及操作。新接口默认要求全局管理权限。</summary>
internal static class AdminSecurity
{
    private static ValueTask<SchedulerAccess?> Resolve(HttpContext http)
    {
        // 内置面板使用独立的会话来源，即使宿主拥有管理员权限也不能代替面板登录。
        if (http.Features.Get<ISchedulerAccessProvider>() is { } local) return local.GetAsync(http);
        if (http.RequestServices.GetService<ISchedulerAccessProvider>() is { } provider) return provider.GetAsync(http);
        var user = http.User;
        var actor = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.Identity?.Name ?? "host";
        var permissions = user.FindAll("scheduler.permission").Select(c => c.Value).ToArray();
        var groups = user.FindAll("scheduler.group").Select(c => c.Value).ToArray();
        // 兼容仅使用宿主整体策略的部署。一旦声明分组或权限，未列出的权限默认拒绝。
        var legacy = permissions.Length == 0 && groups.Length == 0;
        return ValueTask.FromResult<SchedulerAccess?>(new(actor, legacy ? ["*"] : groups, legacy ? ["*"] : permissions));
    }

    // 长连接不能沿用建立时的权限直到断线，推送前仍须核对账号、分组和权限。
    private static bool SameAccess(SchedulerAccess expected, SchedulerAccess current) =>
        expected.Actor == current.Actor && expected.Groups.Order().SequenceEqual(current.Groups.Order()) &&
        expected.Permissions.Order().SequenceEqual(current.Permissions.Order());

    private static SchedulerAccess Effective(SchedulerAccess caller, bool readOnly) =>
        readOnly ? caller with { Permissions = new[] { "view", "audit" }.Where(caller.Allows).ToArray() } : caller;

    /// <summary>按建立管理连接时的只读约束重新核验通知接收者。</summary>
    /// <param name="http">当前长连接请求。</param><param name="access">订阅时确定的有效权限。</param>
    /// <param name="readOnly">面板是否限制修改。</param><returns>授权快照仍然有效时返回真。</returns>
    internal static async ValueTask<bool> IsCurrentAsync(HttpContext http, SchedulerAccess access, bool readOnly) =>
        await Resolve(http) is { } current && SameAccess(access, Effective(current, readOnly));

    private static (string Permission, string Action, bool Global) Required(EndpointFilterInvocationContext ctx)
    {
        var http = ctx.HttpContext;
        var path = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "";
        // 内置用户管理只允许首装账号。单独的系统管理权限不能授予账号管理能力。
        if (path.EndsWith("/users")) return ("users", http.Request.Method == "GET" ? "查看用户" : "创建用户", true);
        if (path.EndsWith("/users/{id:guid}")) return ("users", "调整用户角色或状态", true);
        if (path.EndsWith("/users/{id:guid}/password")) return ("users", "重置用户密码", true);
        if (path.EndsWith("/groups") && http.Request.Method != "GET") return ("edit", "维护任务分组", false);
        if (path.EndsWith("/outbox") || path.EndsWith("/outbox/receipts")) return ("admin", "查询投递回执", true);
        if (path.EndsWith("/outbox/{id:guid}/retry")) return ("admin", "重新核对投递", true);
        if (path.EndsWith("/host-resources")) return ("view", "查看宿主资源", true);
        if (path.EndsWith("/scheduler-health") || path.EndsWith("/worker-capacity")) return ("view", "查看调度健康", true);
        if (path.EndsWith("/nodes")) return ("view", "查看节点名册", true);
        if (path.EndsWith("/work-log"))
            return (SchedulerAccess.Current?.Allows("audit") == true ? "audit" : "admin", "查看启动工作日志", true);
        if (path.EndsWith("/maintenance") || path.EndsWith("/maintenance/tables"))
            return (SchedulerAccess.Current?.Allows("admin") == true ? "admin" :
                SchedulerAccess.Current?.Allows("audit") == true ? "audit" : "delete", "查看数据维护", true);
        if (path.EndsWith("/maintenance/policy")) return ("admin", "调整保留策略", true);
        if (path.EndsWith("/maintenance/preview")) return ("delete", "预览数据清理", true);
        if (path.EndsWith("/maintenance/clean/{id:guid}")) return ("delete", "手动清理数据", true);
        if (path.EndsWith("/settings"))
            return http.Request.Method == "GET" && SchedulerAccess.Current?.Allows("admin") != true
                ? ("audit", "查看系统配置", true) : ("admin", "调整系统配置", true);
        if (path.EndsWith("/alerts")) return ("view", "告警查询", true);
        if (path.EndsWith("/acknowledge")) return ("edit", "告警确认", true);
        if (path.EndsWith("/channels/test")) return ("admin", "渠道测试", true);
        if (path.Contains("/workflows"))
        {
            if (http.Request.Method == "GET") return ("view", "查询流程", true);
            if (ctx.Arguments.OfType<WorkflowCommand>().SingleOrDefault() is { Action: "start" or "retry" or "pause" or "resume" })
                return ("execute", "执行工作流", true);
            return ("edit", "编辑工作流", true);
        }
        if (path.EndsWith("/executions/export")) return ("export", "导出执行记录", false);
        if (path.EndsWith("/jobs/export")) return ("edit", "导出任务", false);
        if (path.EndsWith("/jobs/samples"))
            return ("edit", http.Request.Method == "GET" ? "查看示例任务" : "添加示例任务", false);
        if (path.EndsWith("/jobs/import-preview")) return ("edit", "预览导入", false);
        if (path.EndsWith("/jobs/import")) return ("edit", "导入任务", false);
        if (path.EndsWith("/recover")) return ("edit", "从回收站恢复", false);
        if (path.EndsWith("/configuration")) return ("edit", "读取配置", false);
        if (path.EndsWith("/space/baseline")) return http.Request.Method == "GET" ? ("audit", "查看空间基线", true) : ("admin", "空间采样", true);
        if (path.EndsWith("/channels/status")) return ("admin", "调整通知渠道", true);
        if (path.EndsWith("/space") || path.Contains("/archive/")) return ("audit", "存储管理", true);
        if (path.EndsWith("/audit")) return ("audit", "查看审计", true);
        if (http.Request.Method == "GET") return ("view", "查看", false);
        if (http.Request.Method == "DELETE" || ctx.Arguments.Any(x => x is JobStatusRequest { Status: JobStatus.Deleted }
            or TriggerStatusRequest { Status: TriggerStatus.Deleted } or BatchStatusRequest { Status: JobStatus.Deleted }))
            return ("delete", "删除", false);
        if (path.EndsWith("/prune")) return ("delete", "清理历史", true);
        if (path.EndsWith("/http/test")) return ("execute", "测试请求", true);
        if (path.EndsWith("/http/run-after")) return ("execute", "预约 HTTP 请求", true);
        if (path.EndsWith("/events")) return ("execute", "发布事件", true);
        if (path.EndsWith("/run-plan"))
        {
            var plan = ctx.Arguments.OfType<RunPlan>().Single();
            if (plan.ReplayId != null) return ("replay", "历史重放", false);
            return plan.FromDate != null || plan.Range != null || plan.ToDate != null ? ("backfill", "补跑", false) : ("execute", "手动执行", false);
        }
        if (path.EndsWith("/batch-run")) return ctx.Arguments.OfType<BatchRun>().Single().ReplayFailures ? ("replay", "批量重试", false) : ("execute", "批量执行", false);
        if (path.EndsWith("/delayed-plans/{id:guid}/change")) return ("execute", "变更预约", false);
        if (path.EndsWith("/cancel")) return ("execute", "取消执行", false);
        if (path.EndsWith("/review")) return ("execute", "死信处置", false);
        if (path.EndsWith("/preview-backfill")) return ("backfill", "补跑预览", false);
        if (path.EndsWith("/run")) return ("execute", "执行", false);
        if (path.EndsWith("/run-after")) return ("execute", "延迟执行", false);
        if (path.EndsWith("/suspend") || path.EndsWith("/check")) return ("edit", "暂停或校验规则", false);
        if (path.EndsWith("/restore")) return ("edit", "回滚任务", false);
        if (path.EndsWith("/status") || path.EndsWith("/batch-status")) return ("edit", "调整状态", false);
        if (path.EndsWith("/jobs") || path.EndsWith("/triggers") || path.EndsWith("/{id:guid}")) return ("edit", "保存配置", false);
        return ("admin", "系统管理", true);
    }

    /// <summary>核验账号及授权，记录操作结果，防止读取期间账号或分组改变后仍返回数据。</summary>
    /// <param name="ctx">请求及绑定参数。</param><param name="next">管理端点。</param><returns>授权范围内的结果。</returns>
    internal static async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next, bool readOnly)
    {
        var http = ctx.HttpContext;
        var engine = http.RequestServices.GetRequiredService<SchedulerEngine>();
        var caller = await Resolve(http);
        if (caller == null || string.IsNullOrWhiteSpace(caller.Actor) || caller.Actor.Length > 200) return Results.StatusCode(403);
        // 只读面板同时收窄读取时的参数可见性，避免浏览器收到不可编辑的原始模板。
        var write = http.Request.Method != "GET";
        var effective = Effective(caller, readOnly);
        if (write) effective = effective with { Client = AuditClientReader.Read(http) };
        using var scope = SchedulerAccess.Enter(effective);
        var (permission, action, global) = Required(ctx);
        using var mask = ExecutionRedaction.Enter(http.RequestServices.GetRequiredService<SchedulerOptions>().SensitiveFields);
        var id = Guid.TryParse(http.Request.RouteValues["id"]?.ToString(), out var target) ? target : (Guid?)null;
        string? error = "请求未完成";
        try
        {
            if (!effective.Allows("view") || !effective.Allows(permission) || global && !caller.Global) throw new SchedulerAccessDeniedException();
            var result = await next(ctx);
            var current = await Resolve(http);
            if (current == null || !SameAccess(caller, current)) throw new SchedulerAccessDeniedException();
            if (result is JobRecord job) id = job.Id;
            if (result is TriggerRecord rule) id = rule.Id;
            if (result is BatchRunItem[] batch)
                foreach (var item in batch) await engine.AuditAsync(action, item.Id, item.Error == null, item.Error == null ? null : "目标不可用或未满足执行条件");
            if (ctx.Arguments.OfType<BatchStatusRequest>().FirstOrDefault() is { } changes)
                foreach (var key in changes.Ids.Distinct()) await engine.AuditAsync(action, key, true);
            error = null;
            if (result is JobRecord jobResult && (write || !effective.Allows("edit")))
                return jobResult with { Definition = jobResult.Definition with { PayloadJson = null } };
            return result;
        }
        catch (SchedulerAccessDeniedException) { error = "权限不足或授权已变更"; return Results.StatusCode(403); }
        catch (SchedulerValidationException ex) when (ex.Code != null)
        {
            error = ex.Code;
            if (ex.RetryAfterSeconds is { } seconds)
                ctx.HttpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.Json(new { error = ex.Message, ex.Code, ex.RetryAfterSeconds },
                statusCode: ex.Code == "unavailable" ? 503 : 429);
        }
        catch (SchedulerValidationException ex) { error = "参数、版本或状态校验失败"; return Results.BadRequest(new { error = ex.Message }); }
        finally
        {
            if (write && error != "unavailable" && (id != null || error != null || !ctx.Arguments.Any(x => x is BatchRun or BatchStatusRequest)))
                await engine.AuditAsync(action, id, error == null, error);
        }
    }
}
