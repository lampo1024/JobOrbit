using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace EventScheduler.AdminApi.Remote;

/// <summary>部署在独立执行器宿主的认证入口，只调用宿主绑定的处理函数，不动态解析任务类型。</summary>
public static class ExecutorEndpoint
{
    /// <summary>为一个业务处理器注册执行端点，按执行与分片去重，客户端取消时传递停止信号。</summary>
    /// <param name="app">独立执行器的路由。</param><param name="path">接收地址。</param>
    /// <param name="token">与调度端共享的随机令牌。</param><param name="capacity">本机并发上限。</param>
    /// <param name="execute">按 ExecutionId 和 Index 实现持久幂等的业务函数。</param><returns>路由约定。</returns>
    public static IEndpointConventionBuilder MapSchedulerExecutor(this IEndpointRouteBuilder app, string path, string token, int capacity,
        Func<ShardRequest, CancellationToken, Task<string?>> execute)
    {
        if (string.IsNullOrEmpty(token) || token.Length < 32 || capacity is < 1 or > 256) throw new ArgumentException("请检查执行端认证和容量配置。");
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + token));
        var active = new HashSet<(Guid, int)>();
        var results = new Dictionary<(Guid, int), string?>();
        return app.MapPost(path, async Task<IResult> (HttpContext context) =>
        {
            var http = context.Request;
            var supplied = SHA256.HashData(Encoding.UTF8.GetBytes(http.Headers.Authorization.ToString()));
            if (!CryptographicOperations.FixedTimeEquals(supplied, expected)) return Results.Unauthorized();
            if (!http.IsHttps && context.Connection.RemoteIpAddress is { } ip && !System.Net.IPAddress.IsLoopback(ip))
                return Results.StatusCode(403);
            if (!http.HasJsonContentType()) return Results.BadRequest();
            var ct = context.RequestAborted;
            ShardRequest? request;
            try { request = await http.ReadFromJsonAsync<ShardRequest>(ct); }
            catch (JsonException) { return Results.BadRequest(); }
            if (request == null || request.ExecutionId == Guid.Empty || request.Count is < 1 or > 64 || request.Index < 0 ||
                request.Index >= request.Count || request.Attempt < 1 || string.IsNullOrWhiteSpace(request.JobKey)) return Results.BadRequest();
            var key = (request.ExecutionId, request.Index);
            IResult Reply(string? value) => Results.Ok(new ShardReceipt(request.ExecutionId, request.Index, request.Attempt, value));
            lock (active)
            {
                if (results.TryGetValue(key, out var cached)) return Reply(cached);
                if (active.Contains(key)) return Results.Conflict();
                if (active.Count >= capacity) return Results.StatusCode(429);
                active.Add(key);
            }
            try
            {
                var value = await execute(request, ct);
                if (value?.Length > 4096) value = value[..4096];
                lock (active)
                {
                    if (results.Count >= 4096) results.Remove(results.Keys.First());
                    results[key] = value;
                }
                return Reply(value);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { return Results.StatusCode(500); }
            finally { lock (active) active.Remove(key); }
        });
    }
}
