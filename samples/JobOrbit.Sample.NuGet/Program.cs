using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using JobOrbit;
using JobOrbit.Dashboard;
using JobOrbit.Persistence.MySql;
using JobOrbit.Sample.NuGet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

const string origin = "http://127.0.0.1:5081";
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(origin);
// 面板的筛选条件与实时推送使用枚举名称，须与最小 API 的 JSON 格式保持一致。
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// 两个 NuGet 包会引入调度引擎、契约和管理 API。HTTP 示例只允许回调本进程。
builder.Services.AddJobOrbit(builder.Configuration, sectionName: "JobOrbit")
    .AddJob<SalesSummaryJob>(SalesSummaryJob.HandlerKey)
    .AddHttpJob(origin);
// 已发布的 1.4.0 手工接入默认读取旧配置节，显式绑定以便与整合包示例共用相同配置。
builder.Services.AddJobOrbitDashboard(configure: options =>
{
    options.Path = "/job-orbit";
    builder.Configuration.GetSection("JobOrbit:Dashboard").Bind(options);
    if (options.Path.EndsWith('/')) options.Path = options.Path[..^1];
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "JobOrbit.NuGetDemo";
        options.LoginPath = "/";
    });
builder.Services.AddAuthorization(options =>
    options.AddPolicy("SchedulerAdmin", policy => policy.RequireRole("SchedulerAdmin")));

await using var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// 仅在本机演示时签发临时身份，生产项目应删除此入口并使用宿主已有的登录流程。
app.MapGet("/", async (HttpContext http, DashboardOptions dashboard) =>
{
    if (http.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))
        return Results.NotFound();

    var identity = new ClaimsIdentity(
        [new Claim(ClaimTypes.Name, "本地演示"), new Claim(ClaimTypes.Role, "SchedulerAdmin")],
        CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(new ClaimsPrincipal(identity));
    return Results.LocalRedirect($"{http.Request.PathBase}{dashboard.Path}/");
});
app.MapGet("/demo/health", () => Results.Ok(new { status = "ok", timeUtc = DateTimeOffset.UtcNow }));
app.MapJobOrbitDashboard();

// 调度器是宿主服务，且 HTTP 处理器首次执行就要访问本应用，因此在宿主就绪后再注册任务。
await app.StartAsync();
var scheduler = app.Services.GetRequiredService<IScheduler>();
var jobs = await scheduler.ListJobsAsync();
if (jobs.Count == 0)
{
    // 仅为空库提供初始数据，重启时保留用户在面板中修改的任务、计划和暂停状态。
    var sales = await scheduler.RegisterAsync(
        new JobDefinition("sample-sales", SalesSummaryJob.HandlerKey, Name: "订单金额汇总",
            Group: "demo", PayloadJson: "[128.50, 89.00, 46.80, 239.90]"),
        TriggerDefinition.Rate(30));
    var probe = await scheduler.RegisterAsync(
        new JobDefinition("sample-health", "http", Name: "本地服务健康检查", Group: "demo",
            PayloadJson: JsonSerializer.Serialize(new { method = "GET", url = $"{origin}/demo/health" })),
        TriggerDefinition.Daily("0 * * * * *", "Asia/Shanghai"));

    // 首次打开面板即可查看两种处理器的执行记录，无需等待首个调度周期。
    await scheduler.TriggerNowAsync(sales.Id);
    await scheduler.TriggerNowAsync(probe.Id);
}
await app.WaitForShutdownAsync();
