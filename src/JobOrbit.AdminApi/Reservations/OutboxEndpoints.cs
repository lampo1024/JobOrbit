using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JobOrbit.AdminApi;

/// <summary>投递对账走独立业务库，复用管理端授权和审计，不占用调度命令队列。</summary>
internal static class OutboxEndpoints
{
    /// <summary>注册仅面向全局管理员的查询和重试操作。</summary>
    /// <param name="api">已挂载管理权限过滤器的分组。</param>
    internal static void MapOutbox(this RouteGroupBuilder api)
    {
        api.MapGet("/outbox", (HttpContext http) =>
            http.RequestServices.GetServices<IOutboxDirectory>().Select(x => x.JobKey).ToArray());
        api.MapGet("/outbox/receipts", async (string jobKey, string? businessKey, HttpContext http) =>
        {
            if (businessKey?.Length > 64) throw new SchedulerValidationException("业务标识最多 64 个字符。");
            using var deadline = Deadline(http);
            return await GetSource(http, jobKey).FindAsync(businessKey, deadline.Token);
        });
        api.MapPost("/outbox/{id:guid}/retry", async (Guid id, string jobKey, HttpContext http) =>
        {
            if (SchedulerAccess.Current?.Allows("execute") != true) throw new SchedulerAccessDeniedException();
            using var deadline = Deadline(http);
            if (!await GetSource(http, jobKey).RetryAsync(id, deadline.Token))
                throw new SchedulerValidationException("该投递已处理或不在待核对状态。");
            return Results.Ok();
        });
    }

    // 标识只在显式注册的目标中匹配，遇到重名时拒绝操作，避免投递到错误的业务库。
    private static IOutboxDirectory GetSource(HttpContext http, string key)
    {
        var matches = http.RequestServices.GetServices<IOutboxDirectory>().Where(x => x.JobKey == key).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : throw new SchedulerValidationException("未找到唯一的投递目标。");
    }

    private static CancellationTokenSource Deadline(HttpContext http)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        return timeout;
    }
}
