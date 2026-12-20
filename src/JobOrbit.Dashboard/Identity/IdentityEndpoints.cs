using System.Text.Json;
using JobOrbit.AdminApi;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace JobOrbit.Dashboard;

/// <summary>独立登录、密码管理和首装端点。除防伪握手和登录外必须持有有效的面板会话。</summary>
internal static class IdentityEndpoints
{
    /// <summary>仅接受 JSON 请求体，密码不得经过查询串或 URL。</summary>
    private sealed class Credentials
    {
        public string? Username { get; init; }
        public string? Password { get; init; }
        public string? NewPassword { get; init; }
    }

    /// <summary>首装只提交勾选项的标识，实际任务和规则由 DashboardIdentity 从本地目录解析。</summary>
    private sealed record SetupRequest(string[]? SampleKeys);

    /// <summary>固定的动作标记让路由与审计同步声明，防止自定义面板前缀影响识别。</summary>
    private sealed record IdentityAction(string Name);

    // 登录前没有管理 API 的用户上下文，退出后又会撤销 Cookie，因此在执行前冻结操作人。
    private static async ValueTask<object?> AuditAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next,
        DashboardIdentity identity, IdentityAction operation)
    {
        var http = ctx.HttpContext;
        var login = operation.Name == "登录";
        var actor = login ? identity.LoginActor(ctx.Arguments.OfType<Credentials>().FirstOrDefault()?.Username)
            : http.User.Identity?.Name ?? "未认证";
        var client = AuditClientReader.Read(http);
        var status = 500;
        try
        {
            var result = await next(ctx);
            status = (result as IStatusCodeHttpResult)?.StatusCode ?? http.Response.StatusCode;
            return result;
        }
        finally
        {
            var success = status is >= 200 and < 300;
            var action = login ? (success ? "登录成功" : "登录失败") : operation.Name;
            // 只使用动作和状态映射，禁止序列化请求体、异常原文、接口响应或防伪信息。
            var reason = success ? null : status switch
            {
                429 => "尝试次数过多，请稍后重试",
                401 when login => "账号或密码不正确",
                401 when operation.Name == "修改密码" => "当前密码不正确或会话已失效",
                401 => "会话已失效",
                403 => "权限不足",
                400 when operation.Name == "修改密码" => "新密码不符合要求",
                400 => "提交内容未通过校验",
                409 => "初始化已开始",
                _ => "操作未完成"
            };
            await http.RequestServices.GetRequiredService<SchedulerEngine>().AuditIdentityAsync(actor, action, success, reason, client);
        }
    }

    /// <summary>为内置面板注册独立会话与安装入口，首装期间管理 API 仍处于关闭状态。</summary>
    /// <param name="shell">已设置响应安全头的面板路由组。</param><param name="identity">当前应用内部的账号与启动状态。</param>
    internal static void MapIdentity(this RouteGroupBuilder shell, DashboardIdentity identity)
    {
        var auth = shell.MapGroup("/auth");
        auth.AddEndpointFilter(async (ctx, next) =>
        {
            var http = ctx.HttpContext;
            identity.Identify(http);
            if (HttpMethods.IsPost(http.Request.Method))
            {
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "会话已改变，请刷新后重试。" }); }
            }
            // 防伪校验不通过的请求不会执行身份操作，避免伪造他人账号的操作日志。
            var operation = http.GetEndpoint()?.Metadata.GetMetadata<IdentityAction>();
            return operation == null ? await next(ctx) : await AuditAsync(ctx, next, identity, operation);
        });
        auth.MapGet("/state", (HttpContext http, IAntiforgery antiforgery, DashboardOptions options) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            var name = http.User.Identity?.Name;
            var state = name == null ? "login" : identity.Setup.Latest.State;
            return Results.Json(new { username = name, token = tokens.RequestToken, headerName = tokens.HeaderName,
                setupTheme = options.SetupTheme, state,
                samples = state == "pending" ? identity.Samples.Select(x => new
                {
                    x.Definition.Key, x.Definition.Name, x.Definition.Group, x.Description
                }) : null });
        });
        auth.MapPost("/login", (HttpContext http, Credentials data) =>
            identity.Authenticate(http, data.Username, data.Password)).WithMetadata(new IdentityAction("登录"));
        var secured = auth.MapGroup("");
        secured.AddEndpointFilter(async (ctx, next) => await identity.GetAsync(ctx.HttpContext) == null
            ? Results.Unauthorized() : await next(ctx));
        secured.MapPost("/logout", (HttpContext http) => identity.SignOut(http)).WithMetadata(new IdentityAction("退出登录"));
        secured.MapPost("/password", (HttpContext http, Credentials data) =>
            identity.Authenticate(http, http.User.Identity!.Name, data.Password, data.NewPassword ?? ""))
            .WithMetadata(new IdentityAction("修改密码"));
        secured.MapPost("/initialize", (HttpContext http, SetupRequest? request) =>
            identity.Initialize(http, request?.SampleKeys)).WithMetadata(new IdentityAction("启动初始化"));
        secured.MapGet("/progress", () => new ProgressStream(identity));
    }

    /// <summary>首次连接与重连均立即返回完整阶段记录，之后等待服务端信号。长连接定期复核登录状态。</summary>
    private sealed class ProgressStream(DashboardIdentity identity) : IResult
    {
        /// <summary>推送真实迁移阶段。断开连接只释放当前订阅，建表和恢复由宿主管理。</summary>
        /// <param name="http">已经通过面板登录检查的请求。</param><returns>完成、登出、断开或宿主停机时结束。</returns>
        public async Task ExecuteAsync(HttpContext http)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted,
                http.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
            var ct = lifetime.Token;
            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            var response = http.Response;
            response.ContentType = "text/event-stream";
            response.Headers["X-Accel-Buffering"] = "no";
            InitializationStep? first = null;
            var sent = 0;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    if (await identity.GetAsync(http) == null)
                    {
                        await response.WriteAsync("event: revoked\ndata: {}\n\n", ct);
                        return;
                    }
                    var (steps, changed) = identity.Setup.Read();
                    // 重试会重建记录，第一条对象变化即从头发送。正常推进只推本次新增的步骤。
                    if (!ReferenceEquals(first, steps[0]))
                    {
                        first = steps[0];
                        sent = 0;
                    }
                    if (sent < steps.Length)
                    {
                        var data = JsonSerializer.Serialize(steps[sent..], JsonSerializerOptions.Web);
                        await response.WriteAsync("event: progress\ndata: " + data + "\n\n", ct);
                        sent = steps.Length;
                    }
                    else await response.WriteAsync(": keep-alive\n\n", ct);
                    await response.Body.FlushAsync(ct);
                    if (steps[^1].State is "ready" or "failed") return;
                    try { await changed.WaitAsync(TimeSpan.FromSeconds(15), ct); }
                    catch (TimeoutException) { /* 等待人工启动时维持代理连接。 */ }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }
    }
}
