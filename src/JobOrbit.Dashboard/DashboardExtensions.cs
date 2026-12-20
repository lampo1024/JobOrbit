using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using JobOrbit.AdminApi;

namespace JobOrbit.Dashboard;

public sealed class DashboardOptions
{
    public bool Enabled { get; set; } = true;
    internal const string DefaultPath = "/job-orbit";
    /// <summary>管理面板的挂载前缀。配置可带末尾斜杠，路由组和会话 Cookie 使用相同的规范路径。</summary>
    public string Path { get; set; } = DefaultPath;
    public string AuthorizationPolicy { get; set; } = "SchedulerAdmin";
    public bool ReadOnly { get; set; }
    public string Title { get; set; } = "JobOrbit";
    /// <summary>内置登录和初始化界面的外观。仅接受固定值，避免把原始配置写入 HTML。</summary>
    public string SetupTheme { get; set; } = "Dark";

    internal void Validate()
    {
        SetupTheme = SetupTheme?.Trim().ToLowerInvariant() switch
        {
            "dark" => "Dark",
            "light" => "Light",
            _ => throw new ArgumentException("JobOrbit:Dashboard:SetupTheme 仅支持 Dark 或 Light。")
        };
        // 只移除访问地址末尾的一个斜杠，保留对空路径段、根路径和路径穿越的校验。
        if (Path?.EndsWith('/') == true) Path = Path[..^1];
        if (string.IsNullOrWhiteSpace(Path) || !Path.StartsWith('/') || Path.EndsWith('/') ||
            Path.Split('/').Skip(1).Any(x => x.Length == 0 || x is "." or ".." || x.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))))
            throw new ArgumentException("JobOrbit:Dashboard:Path 必须是以 / 开头的非根路径，例如 /job-orbit 或 /ops/jobs。");
        if (string.IsNullOrWhiteSpace(AuthorizationPolicy) || string.IsNullOrWhiteSpace(Title))
            throw new ArgumentException("Dashboard authorization policy and title are required.");
    }
}

public static class DashboardExtensions
{
    private const string ResourcePrefix = "JobOrbit.Dashboard.Asset.";
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static IServiceCollection AddJobOrbitDashboard(this IServiceCollection services,
        IConfiguration? configuration = null, Action<DashboardOptions>? configure = null)
    {
        var options = new DashboardOptions();
        configuration?.GetSection("Scheduler:Dashboard").Bind(options);
        configuration?.GetSection("JobOrbit:Dashboard").Bind(options);
        configure?.Invoke(options);
        options.Validate();
        services.TryAddSingleton(options);
        services.TryAddScoped<SetupExamples>();
        services.AddAuthorization();
        services.AddAntiforgery(); // 复用宿主的防伪配置，不覆盖认证、Cookie 或 Header 设置。
        return services;
    }

    /// <summary>使用宿主现有认证和授权。静态文件、会话、API 均在同一授权组内。</summary>
    public static IEndpointRouteBuilder MapJobOrbitDashboard(this IEndpointRouteBuilder endpoints,
        string? path = null)
        => MapDashboard(endpoints, path, null);

    /// <summary>在调度器启动前挂接首装协调器，避免等待建表完成后才开始监听登录页面。</summary>
    /// <param name="app">Web 宿主。</param><param name="config">独立管理员的引导配置。</param>
    internal static void MapBuiltInDashboard(WebApplication app, IConfiguration config)
    {
        var identity = new DashboardIdentity(config, app.Environment, app.Services.GetRequiredService<DashboardOptions>().Path,
            SetupExamples.Catalog(app.Services), app.Services.GetRequiredService<ISchedulerStore>() is MemorySchedulerStore);
        app.Services.GetRequiredService<SchedulerEngine>().Initialization = identity.Setup;
        var workLog = app.Services.GetRequiredService<JobOrbitWorkLog>();
        workLog.DirectoryPath ??= identity.PrivateDirectory;
        workLog.Write("面板", identity.Setup.Latest.State == "pending" ? "内置认证已就绪，等待管理员首次确认" : "内置认证已就绪，自动恢复调度");
        MapDashboard(app, null, identity);
    }

    // 内置模式只匿名提供无业务数据的登录外壳。会话和全部管理路由共用下层认证过滤器。
    private static IEndpointRouteBuilder MapDashboard(IEndpointRouteBuilder endpoints, string? path, DashboardIdentity? identity)
    {
        var configured = endpoints.ServiceProvider.GetRequiredService<DashboardOptions>();
        if (!configured.Enabled) return endpoints;
        var options = new DashboardOptions
        {
            Enabled = true,
            Path = path ?? configured.Path,
            AuthorizationPolicy = configured.AuthorizationPolicy,
            ReadOnly = configured.ReadOnly,
            SetupTheme = configured.SetupTheme,
            Title = configured.Title
        };
        options.Validate();
        var samples = identity?.Samples ?? SetupExamples.Catalog(endpoints.ServiceProvider);
        // 若资源未随包构建，启动即报错，不返回一个空白 Dashboard。
        using (var index = typeof(DashboardExtensions).Assembly.GetManifestResourceStream(ResourcePrefix + "index.html"))
            if (index is null) throw new InvalidOperationException("Embedded dashboard assets are missing.");
        var shell = endpoints.MapGroup(options.Path);
        if (identity == null) shell.RequireAuthorization(options.AuthorizationPolicy);
        else shell.AllowAnonymous();
        endpoints.ServiceProvider.GetService<JobOrbitWorkLog>()?.Write("面板",
            $"管理面板已启用，认证方式 {(identity == null ? "宿主" : "内置")}，访问模式 {(options.ReadOnly ? "只读" : "读写")}");
        shell.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers["X-Frame-Options"] = "DENY";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            return await next(context);
        });
        var group = shell.MapGroup("");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (identity != null)
            {
                if (identity.Identify(http) == null) return Results.Unauthorized();
                if (identity.Setup.Latest.State != "ready")
                    return Results.Json(new { error = "调度器尚未就绪。" }, statusCode: 503);
            }
            if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
            {
                if (options.ReadOnly) return Results.StatusCode(StatusCodes.Status403Forbidden);
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "Invalid antiforgery token. Refresh the dashboard." }); }
            }
            return await next(context);
        });
        shell.MapGet("/", (HttpContext http) =>
        {
            // 相对资源/API URL 需要尾部斜杠，且必须支持宿主 PathBase。
            if (!(http.Request.Path.Value ?? "").EndsWith('/'))
                return Results.LocalRedirect((http.Request.PathBase + new PathString(options.Path + "/")).Value!);
            if (identity == null) return Asset("index.html");
            using var reader = new StreamReader(typeof(DashboardExtensions).Assembly.GetManifestResourceStream(ResourcePrefix + "index.html")!);
            var marker = $"<head><meta name=\"joborbit-auth\" content=\"internal\"><meta name=\"joborbit-setup-theme\" content=\"{options.SetupTheme}\">";
            return Results.Content(reader.ReadToEnd().Replace("<head>", marker), "text/html; charset=utf-8");
        });
        shell.MapGet("/assets/{file}", (string file) =>
            file == "index.html" || file.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                ? Results.NotFound() : Asset(file));
        group.MapGet("/session", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            var account = identity?.Describe(http);
            return Results.Json(new
            {
                token = tokens.RequestToken,
                headerName = tokens.HeaderName,
                roleLabel = account?.Label,
                canManageUsers = !options.ReadOnly && account?.IsOwner == true,
                httpJobOrigins = http.RequestServices.GetService<HttpJobOptions>()?.AllowedOrigins,
                // 前端开发服务可独立升级，旧后端仅支持 HTTP 任务模板，不能提交独立预约。
                supportsHttpReservations = true,
                supportsOutbox = !options.ReadOnly && http.RequestServices.GetServices<IOutboxDirectory>().Any(),
                supportsJobSamples = samples.Length > 0,
                serverUtc = http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(),
                readOnly = options.ReadOnly,
                title = options.Title
            });
        });
        if (identity != null) shell.MapIdentity(identity);
        var api = AdminEndpoints.MapProtectedApi(group.MapGroup("/api"), options.ReadOnly);
        identity?.MapUsers(api);
        SetupExamples.MapSamples(api, samples, identity);
        return endpoints;
    }

    private static IResult Asset(string name)
    {
        var stream = typeof(DashboardExtensions).Assembly.GetManifestResourceStream(ResourcePrefix + name);
        if (stream is null) return Results.NotFound();
        if (!ContentTypes.TryGetContentType(name, out var type)) type = "application/octet-stream";
        return Results.File(stream, type);
    }
}
