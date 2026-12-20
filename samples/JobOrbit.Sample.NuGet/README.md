# JobOrbit NuGet 接入示例

这是一个可单独复制运行的 .NET 10 Web 项目。项目直接引用 NuGet.org 上的 [JobOrbit.Dashboard 1.4.0](https://www.nuget.org/packages/JobOrbit.Dashboard/1.4.0) 和 [JobOrbit.Persistence.MySql 1.4.0](https://www.nuget.org/packages/JobOrbit.Persistence.MySql/1.4.0)。NuGet 会自动还原其余三个模块。面板资源已内嵌，无需安装 Node.js 或构建仓库中的源码项目。

## 本地运行

在当前目录执行以下命令。

```shell
dotnet run
```

打开 [http://127.0.0.1:5081/](http://127.0.0.1:5081/)。根路径为本机浏览器签发演示身份并跳转到管理面板。按 Ctrl+C 停止。默认使用内存存储，进程退出后数据清空。

本示例在 [appsettings.json](appsettings.json) 中将 `JobOrbit:Dashboard:Path` 设为 `/job-orbit`。如改为 `/ops/tasks`，重启后根路径会自动跳转到 `/ops/tasks/`。无需修改登录代码或前端资源。

**仅限本地演示。** 本机用户无需密码即可进入管理面板。请勿通过反向代理暴露此服务。接入业务系统时请移除根路径的演示登录，使用宿主自己的认证，并将 `SchedulerAdmin` 策略绑定到实际管理员角色。

## 观察任务

空库首次启动时会创建以下两个任务，并各执行一次。只要库里已有任务，重启就会保留原有配置和暂停状态。

| 任务 | 调度规则 | 在「执行历史 → 详情」中查看 |
| --- | --- | --- |
| 订单金额汇总 | 每 30 秒 | 4 笔订单共 504.20 元，平均 126.05 元，另有处理进度与日志 |
| 本地服务健康检查 | 上海时区每分钟第 0 秒 | HTTP 请求地址、状态码和响应 JSON |

打开「任务管理」编辑「订单金额汇总」，将参数改为 `[10.50, 20.00, 30.10]`，保存并立即执行。在最新的结果中应看到总额 60.60 元、平均金额 20.20 元。

- [Program.cs](Program.cs) 注册处理器、挂载面板并创建任务和触发器。内置 HTTP 处理器只允许请求当前示例的本地地址。
- [SalesSummaryJob.cs](SalesSummaryJob.cs) 演示如何实现 `IScheduledJob<SalesSummary>`，上报进度、响应取消并返回结构化结果。

## 通过 C# 创建任务

想复用本项目的 `SalesSummaryJob`，可在 `Program.cs` 的 `await app.WaitForShutdownAsync();` 前试运行下面两段代码。第一段创建每天 21:00 的对账计划。第二段模拟收到一笔批次消息，30 秒后汇总这笔订单金额。请在测试环境中使用这些模拟数据。

```csharp
var closing = await scheduler.ScheduleAsync<SalesSummaryJob>(
    "sample-closing", TriggerDefinition.Daily("0 0 21 * * *", "Asia/Shanghai"),
    new decimal[] { 120.50m, 30m }, name: "晚间对账", group: "demo");

// 同一批次重投时复用业务系统保存的批次 ID。
var batchId = Guid.NewGuid();
var executionId = await scheduler.ScheduleAfterAsync<SalesSummaryJob>(
    TimeSpan.FromSeconds(30), new decimal[] { 18.80m, 21.20m },
    requestId: batchId, jobKey: "sample-batch");
Console.WriteLine($"对账任务 {closing.Id}，延迟汇总执行 {executionId}");
```

在「延迟计划」查看倒计时，到期后从「执行历史」查看汇总结果，应为 40 元。这里每次启动都会模拟一个新批次。真实项目应在接收业务消息时调用第二段。更多示例见[代码调度入门](../../README.md#代码调度入门)、[工作日与周期任务](../../README.md#定时任务示例)和[订单超时与支付撤销](../../README.md#订单超时与支付撤销)。

## 使用独立 MySQL 库

先创建空库 `joborbit_nuget_demo`。使用专用账号，确保有此库的建表、迁移和读写权限。同一数据库同时只运行一个调度实例。

在 PowerShell 中设置当前进程的连接字符串后运行。已有的 `Storage.Provider = Auto` 配置会自动选择 MySQL。凭据仅用于本机运行，请勿写入项目文件。

```powershell
$env:ConnectionStrings__NuGetDemo = Read-Host '输入完整的 MySQL 连接字符串' -MaskInput
dotnet run
```

连接字符串示例为 `Server=127.0.0.1;Port=3306;Database=joborbit_nuget_demo;User ID=demo_user;Password=REPLACE;`。如需切回内存模式，在启动前执行 `Remove-Item Env:ConnectionStrings__NuGetDemo`。
