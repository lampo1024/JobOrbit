using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using EventScheduler.AdminApi;

namespace EventScheduler.Dashboard;

public sealed class DashboardOptions
{
    public bool Enabled { get; set; } = true;
    public string Path { get; set; } = "/scheduler";
    public string AuthorizationPolicy { get; set; } = "SchedulerAdmin";
    public bool ReadOnly { get; set; }
    public string Title { get; set; } = "EventScheduler";

    internal void Validate()
    {
        // 不允许根路径、路由模板、查询字符串或路径穿越。
        if (string.IsNullOrWhiteSpace(Path) || !Path.StartsWith('/') || Path.EndsWith('/') ||
            Path.Split('/').Skip(1).Any(x => x.Length == 0 || x is "." or ".." || x.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))))
            throw new ArgumentException("Dashboard Path must be a non-root literal path such as /scheduler.");
        if (string.IsNullOrWhiteSpace(AuthorizationPolicy) || string.IsNullOrWhiteSpace(Title))
            throw new ArgumentException("Dashboard authorization policy and title are required.");
    }
}

public static class DashboardExtensions
{
    private const string ResourcePrefix = "EventScheduler.Dashboard.Asset.";
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static IServiceCollection AddEventSchedulerDashboard(this IServiceCollection services,
        IConfiguration? configuration = null, Action<DashboardOptions>? configure = null)
    {
        var options = new DashboardOptions();
        configuration?.GetSection("Scheduler:Dashboard").Bind(options);
        configure?.Invoke(options);
        options.Validate();
        services.TryAddSingleton(options);
        services.AddAuthorization();
        services.AddAntiforgery(); // 复用宿主的防伪配置，不覆盖认证、Cookie 或 Header 设置。
        return services;
    }

    /// <summary>使用宿主现有认证和授权。静态文件、会话、API 均在同一授权组内。</summary>
    public static IEndpointRouteBuilder MapEventSchedulerDashboard(this IEndpointRouteBuilder endpoints,
        string? path = null)
    {
        var configured = endpoints.ServiceProvider.GetRequiredService<DashboardOptions>();
        if (!configured.Enabled) return endpoints;
        var options = new DashboardOptions
        {
            Enabled = true,
            Path = path ?? configured.Path,
            AuthorizationPolicy = configured.AuthorizationPolicy,
            ReadOnly = configured.ReadOnly,
            Title = configured.Title
        };
        options.Validate();
        // 若资源未随包构建，启动即报错，不返回一个空白 Dashboard。
        using (var index = typeof(DashboardExtensions).Assembly.GetManifestResourceStream(ResourcePrefix + "index.html"))
            if (index is null) throw new InvalidOperationException("Embedded dashboard assets are missing.");
        var group = endpoints.MapGroup(options.Path).RequireAuthorization(options.AuthorizationPolicy);
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            http.Response.Headers["X-Frame-Options"] = "DENY";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
            {
                if (options.ReadOnly) return Results.StatusCode(StatusCodes.Status403Forbidden);
                try { await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http); }
                catch (AntiforgeryValidationException) { return Results.BadRequest(new { error = "Invalid antiforgery token. Refresh the dashboard." }); }
            }
            return await next(context);
        });
        group.MapGet("/", (HttpContext http) =>
        {
            // 相对资源/API URL 需要尾部斜杠，且必须支持宿主 PathBase。
            if (!(http.Request.Path.Value ?? "").EndsWith('/'))
                return Results.LocalRedirect((http.Request.PathBase + new PathString(options.Path + "/")).Value!);
            return Asset("index.html");
        });
        group.MapGet("/assets/{file}", (string file) =>
            file == "index.html" || file.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                ? Results.NotFound() : Asset(file));
        group.MapGet("/session", (HttpContext http, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(http);
            return Results.Json(new
            {
                token = tokens.RequestToken,
                headerName = tokens.HeaderName,
                httpJobOrigins = http.RequestServices.GetService<HttpJobOptions>()?.AllowedOrigins,
                readOnly = options.ReadOnly,
                title = options.Title
            });
        });
        group.MapEventSchedulerAdmin("/api", options.AuthorizationPolicy, options.ReadOnly);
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
