# JobOrbit · 任务轨道

JobOrbit is an event-driven job scheduler for .NET 10 with Cron, interval and event triggers, workflows, execution history and an optional ASP.NET Core dashboard.

JobOrbit 可直接运行在 .NET 宿主中，支持内存和 MySQL 存储。管理面板内嵌前端资源，使用方无需部署 Node.js。

| 包 | 用途 |
| --- | --- |
| JobOrbit.Core | 调度引擎、内存存储、重试和 HTTP 处理器 |
| JobOrbit.Abstractions | 任务接口、调度契约与数据模型 |
| JobOrbit.Persistence.MySql | MySQL 持久化、配置绑定和数据库迁移 |
| JobOrbit.AdminApi | ASP.NET Core 管理接口 |
| JobOrbit.Dashboard | 含管理接口的可嵌入控制台，支持实时更新、版本回滚和运行统计 |

## 1.2.1 更新

修复弹窗中靠近边缘的输入框和日期选择器聚焦时光圈被截断的问题。保留原有表单尺寸、滚动区域和固定操作栏。

升级时请将直接引用的 JobOrbit 包一并更新到 1.2.1。MySQL 沿用第 8 版表结构。

## 1.2.0 更新

- 管理员可以在线调整调度参数、查看历史版本并恢复配置。
- 数据维护页展示表行数，支持按分类预览、手动清理和自动保留策略。已确认的清理会在刷新后继续执行，进度通过 SSE 推送。
- 管理面板支持页面链接及浏览器前进、后退。可直接访问 `/scheduler/#/settings` 和 `/scheduler/#/maintenance`。

## 快速开始

在 .NET 10 控制台项目中安装以下两个包。

```shell
dotnet add package JobOrbit.Core --version 1.2.1
dotnet add package Microsoft.Extensions.Hosting --version 10.0.16
```

将以下代码保存为 `Program.cs`，运行 `dotnet run`。示例使用内存存储，启动后手动触发一次，之后每分钟执行一次。按 Ctrl+C 退出。

```csharp
using JobOrbit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddJobOrbit().AddJob<ReportJob>("report");

using var host = builder.Build();
await host.StartAsync();
var scheduler = host.Services.GetRequiredService<IScheduler>();
var job = await scheduler.RegisterAsync(new("minute-report", "report"), TriggerDefinition.Rate(60));
await scheduler.TriggerNowAsync(job.Id);
await host.WaitForShutdownAsync();

/// <summary>由 JobOrbit 调用，演示如何向执行日志写入本次任务的结果。</summary>
public sealed class ReportJob : IScheduledJob
{
    /// <summary>记录本次报表任务的执行编号。</summary>
    /// <param name="context">当前任务和执行信息。</param>
    /// <param name="cancellationToken">调度器发出的取消信号。</param>
    /// <returns>报表处理完成时结束的异步操作。</returns>
    public ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var message = $"Report {context.ExecutionId} completed";
        context.Journal.SetResult(message);
        Console.WriteLine(message);
        return ValueTask.CompletedTask;
    }
}
```

## MySQL 与管理面板

在已有身份认证的 ASP.NET Core 项目中安装以下两个包。它们会引入所需的 JobOrbit 依赖。

```shell
dotnet add package JobOrbit.Persistence.MySql --version 1.2.1
dotnet add package JobOrbit.Dashboard --version 1.2.1
```

使用上面的 `ReportJob` 类型。在宿主中注册调度器和管理面板，并将授权策略对接到自己的角色系统。

```csharp
using JobOrbit;
using JobOrbit.Dashboard;
using JobOrbit.Persistence.MySql;

var builder = WebApplication.CreateBuilder(args);
// 在这里注册宿主已有的浏览器登录方案。
builder.Services.AddAuthorization(options =>
    options.AddPolicy("SchedulerAdmin", policy => policy.RequireRole("SchedulerAdmin")));
builder.Services.AddJobOrbit(builder.Configuration).AddJob<ReportJob>("report");
builder.Services.AddJobOrbitDashboard(builder.Configuration);

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapJobOrbitDashboard();
app.Run();
```

- 将 `Scheduler__Storage__Provider` 设为 `MySql`，通过环境变量 `ConnectionStrings__Scheduler` 指向已创建的专用数据库。组件会在启动时迁移表结构。同一数据库同时只运行一个调度所有者。
- 使用具有 `SchedulerAdmin` 角色的账号访问 `/scheduler/`。在任务管理中创建任务并选择 `report` 处理器，再为任务添加触发器。
- 为保证历史配置和 HTTP 执行快照可解密，请持久化 ASP.NET Core Data Protection 密钥环，并在重新部署时保持应用标识一致。

## License

JobOrbit is distributed under the MIT License. The Dashboard package includes third-party notices in `THIRD-PARTY-NOTICES.md`.
