# JobOrbit · 任务轨道

JobOrbit 是运行在 .NET 10 / .NET 11 宿主中的任务调度器。它把时间计划、业务事件、工作流和执行记录放在一起管理。任务可调用 C# 处理器或 HTTP 接口。内嵌管理面板提供中文 Cron 编辑器、执行详情、版本回滚、负载巡检和实时进度。

**JobOrbit 1.4.0** 支持在 C# 中创建定时任务和延迟预约，可在面板中直接预约 HTTP 请求、查看倒计时和取消计划。仓库中的 [NuGet 独立示例](samples/JobOrbit.Sample.NuGet/README.md) 固定使用 1.2.1，演示旧版手工接入。两种示例的认证和启动方式不同。

[快速运行](#快速运行) · [Web 接入](#web-接入) · [Worker 接入](#worker-接入) · [扫描与注册](#扫描与注册) · [调度场景](#调度场景) · [HTTP 任务](#http-任务) · [配置参考](#配置参考) · [工作日志](#工作日志) · [实时执行日志](#实时执行日志) · [运维与排障](#运维与排障) · [构建与升级](#构建与升级)

## 快速运行

| 你要做的事 | 推荐入口 | 需要准备 |
| --- | --- | --- |
| 先在本机体验控制台 | [WebApi 源码示例](samples/JobOrbit.Sample.WebApi) | .NET SDK、Node.js 22.12+、自设管理员密码 |
| 在已有 ASP.NET Core 应用中调度 | `JobOrbit.AspNetCore` | 引用一个整合包，注册服务并映射面板 |
| 在后台进程或容器中调度 | `JobOrbit.Persistence.MySql` | Generic Host，可选 MySQL，无需浏览器 |
| 只需内存队列、手工注册 | `JobOrbit.Core` | 已有 .NET 宿主 |
| 进程重启后恢复计划和历史 | [MySQL 配置](#存储与主备) | 已存在的专用数据库，首次初始化时建表 |
| 只需调用现有 HTTP 接口 | [内置 HTTP 处理器](#http-任务) | 配置目标来源，在面板中填写请求 |
| 查为什么任务没有加载 | [启动工作日志](#工作日志) | 控制台「节点管理 → 工作日志」或宿主日志 |

### 从源码运行 Web 示例

在仓库根目录使用 PowerShell 7。以下命令选择 .NET 10，在 .NET 11 SDK 环境可将 `net10.0` 换成 `net11.0`。首次构建会还原 NuGet 和 npm 依赖，使用已构建的 NuGet 包无需安装 Node.js。

```powershell
$env:JobOrbit__Authentication__Password = Read-Host '首次管理员密码，8 至 256 位' -MaskInput
dotnet run --project samples/JobOrbit.Sample.WebApi -f net10.0
```

1. 打开 [管理面板](http://127.0.0.1:5080/scheduler/)，使用 `admin` 和刚才输入的密码登录。已有账号文件时，使用先前保存的密码。
2. 点击「开始初始化」。示例默认使用内存，配置 MySQL 后会看到连接、版本校验、建表或迁移等实际步骤。完成后进入控制台。
3. 打开「节点管理 → 工作日志」，搜索 `demo.log`，确认处理器注册成功。
4. 在「任务管理」新建任务，标识填 `demo-minute`，处理器选 `demo.log`。在触发器页签用可视化编辑器选择每分钟运行，核对中文说明和未来 5 次时间再保存。
5. 点击任务行的执行图标，从底栏「查看全部」进入实时日志页。在「执行历史」打开详情，可以看到进度、日志和返回结果。内存模式关闭进程后不会保留业务数据。

只想体验已发布的 1.2.1 可运行 `dotnet run --project samples/JobOrbit.Sample.NuGet`，然后打开 [5081 示例](http://127.0.0.1:5081/)。该示例仅在本地自动登录，不能用于验证内置首装和工作日志。

### 用示例演示订单超时和定时任务

以下场景使用 1.4.0 新增的调度接口。想快速查看全部结果，可以直接运行独立演示，约 8 秒后自动退出。演示使用独立内存宿主，不占用 Web 端口，也不会修改现有数据库。

```powershell
dotnet run --project samples/JobOrbit.Sample.WebApi -f net10.0 -- --demo
```

在 Web 示例的「任务管理」中按「订单演示」或「调度演示」分组筛选，点击执行图标并选择「立即执行」。在「执行历史 → 详情」查看返回结果。

| 演示入口 | 操作和预期结果 |
| --- | --- |
| 下单 · 超时未支付自动取消 | 默认创建一笔 30 秒后到期的模拟订单。执行结果中有订单 ID、截止时间和预约 ID。在「延迟计划」粘贴订单 ID 即可查看倒计时。到期仍未付款时订单变为已取消 |
| 付款 · 撤销超时检查 | 不传参数时新建一笔订单并立即支付。要给上一笔订单付款，勾选「使用临时参数」并填入 `{"orderId":"上一笔结果中的订单 GUID"}`。支付成功后，对应的检查记录变为已取消，订单状态为已支付 |
| 查询最近订单 | 返回最近 20 笔订单，可在到期前后各执行一次对照结果 |
| 创建定时任务与事件示例 | 创建 7 种触发规则，另预约 5 秒后的提醒。观察打包和发货通知的先后顺序、固定频率和固定延迟的差异，并在触发器中查看工作日早报和月末对账的下次时间 |

下单时可用临时参数 `{"timeoutSeconds":1800}` 演示完整的 30 分钟支付窗口。为方便观察，命令行演示将窗口缩短到 3 秒。示例订单保存在进程内，即使调度器使用 MySQL，重启也不会恢复这些模拟订单。示例不会调用真实支付、物流或通知服务。

「订单到期检查」和「延迟提醒」由前述操作自动预约。重复运行定时演示会再次发布付款事件和预约提醒，已完成的一次性任务与已达到三次上限的高频规则不会重复创建。

示例源码包括 [订单和支付回调](samples/JobOrbit.Sample.WebApi/Scenarios/Orders.cs)、[调度场景](samples/JobOrbit.Sample.WebApi/Scenarios/SchedulingScenarios.cs) 和 [命令行演示](samples/JobOrbit.Sample.WebApi/Scenarios/ScenarioRunner.cs)。

### 从 NuGet.org 安装

ASP.NET Core 项目只需直接引用 [JobOrbit.AspNetCore](https://www.nuget.org/packages/JobOrbit.AspNetCore/1.4.0)。已有 Generic Host 的 Worker 项目可直接引用 [JobOrbit.Persistence.MySql](https://www.nuget.org/packages/JobOrbit.Persistence.MySql/1.4.0)。请将直接引用的 JobOrbit 包保持在同一版本。

```shell
dotnet add package JobOrbit.AspNetCore --version 1.4.0
```

### 安装本地包

先按[构建与升级](#构建与升级)生成六个相同版本的包。在新项目目录执行下面的命令，将 `$feed` 改为实际存放 `.nupkg` 的目录。保留原有包源以还原第三方依赖。

```powershell
$feed = 'D:\packages\joborbit'
dotnet add package JobOrbit.AspNetCore --version 1.4.0 --no-restore
dotnet restore -p:RestoreAdditionalProjectSources="$feed"
```

Worker 项目将包名改为 `JobOrbit.Persistence.MySql`。

## Web 接入

以下例子适用于空的 ASP.NET Core 项目（`dotnet new web`）。使用 [Web 整合包](src/JobOrbit.AspNetCore) 后，保留项目自己的业务路由和服务即可。默认面板使用独立账号，宿主无需注册其他身份认证方案。

**Program.cs**

```csharp
using JobOrbit;

var builder = WebApplication.CreateBuilder(args);
builder.AddJobOrbit();

var app = builder.Build();
app.MapGet("/", () => "JobOrbit example");
app.MapJobOrbit();
app.Run();

/// <summary>示例处理器由 JobOrbit 扫描，运行时通过作用域解析业务依赖。</summary>
[JobHandler("report")]
public sealed class ReportJob : IScheduledJob<string>
{
    /// <summary>生成一条可以在执行详情中查看的结果。</summary>
    /// <param name="context">本次执行的计划时间及日志。</param>
    /// <param name="cancellationToken">取消或超时信号。</param>
    /// <returns>保存到执行报告的文本。</returns>
    public ValueTask<string> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        context.Journal.Log("已读取计划时间");
        context.Journal.Report(50);
        return ValueTask.FromResult($"报表生成完成，计划时间 {context.ScheduledAtUtc:O}");
    }
}
```

**appsettings.json** 中注册每分钟执行一次的任务。`Password` 留空是为了避免把密码写进示例仓库。首次启动前在本机填写，或设置 `JobOrbit__Authentication__Password`。

```json
{
  "JobOrbit": {
    "Authentication": {
      "Username": "admin",
      "Password": "",
      "SessionMinutes": 480,
      "AutoInitialize": false
    },
    "Dashboard": {
      "Enabled": true,
      "Path": "/scheduler",
      "Title": "JobOrbit",
      "SetupTheme": "Dark",
      "ReadOnly": false
    },
    "Storage": { "Provider": "Memory" },
    "MaxWorkers": 4,
    "ExecutionLogCapacity": 300,
    "Jobs": [
      { "Key": "minute-report", "Name": "分钟报表", "HandlerKey": "report", "IntervalSeconds": 60 }
    ]
  }
}
```

```powershell
$env:JobOrbit__Authentication__Password = Read-Host '首次管理员密码' -MaskInput
dotnet run --no-launch-profile --urls http://127.0.0.1:5080
```

进入 `/scheduler/` 完成首次确认。在「任务管理」能看到 `minute-report`。启动任务按 Key 创建，已有记录会保留面板上的修改、暂停和删除状态。要让内存改为 MySQL，记得将上面的 `Storage.Provider` 一起改为 `MySql`。

### 登录与初始化

- 内置模式管理一个超级管理员。首次映射面板时创建 `administrator.json`，保存账号、密码哈希和安装标记。默认目录为服务账号的本地应用数据目录下的 `JobOrbit/<实例标识>`，由应用名、环境名和挂载路径区分。可用 `Authentication.DataDirectory` 指定绝对路径。
- 创建账号后可以移除初始密码。修改配置中的初始密码不会重置已有账号。点击右上角头像，选择「修改密码」即可在当前页弹窗中完成改密，保存后该进程的其他会话将失效。在同一菜单中选择「退出登录」并确认后会撤销当前会话，重启进程后需要重新登录。
- 首装确认前不派发任务，已登录的管理 API 返回 503。初始化通过 SSE 实时推送，页面逐步回放实际记录，点击「跳过动画」可查看最新状态。刷新可重新连接，关闭浏览器不会取消后台工作。
- 首装成功后重启自动恢复。无人值守部署可设 `Authentication.AutoInitialize=true`。即使使用已有数据库，新安装目录也会进入首次确认流程。请保留账号目录和 Data Protection 密钥环，两者用途不同。
- 只需后台调度时，省略 `app.MapJobOrbit()` 或关闭 `Dashboard.Enabled`。需要复用已有宿主账号、分组权限时，显式设置 `Authentication.Mode=Host`，并配置宿主认证与授权策略。此模式由宿主控制访问并自动启动，详见[面板集成](docs/Dashboard集成方案.md)。

## Worker 接入

在 `dotnet new worker` 项目安装 `JobOrbit.Persistence.MySql`。用下面内容替换 `Program.cs`，并把上一节的 `ReportJob` 放入同一项目的 `ReportJob.cs`，文件开头加 `using JobOrbit;`。Worker 会自动打开存储、校验任务并启动工作线程。

```csharp
using JobOrbit;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.AddJobOrbit();
using var host = builder.Build();
await host.RunAsync();
```

```json
{
  "JobOrbit": {
    "Storage": { "Provider": "Memory" },
    "Jobs": [
      { "Key": "report-10s", "HandlerKey": "report", "IntervalSeconds": 10 },
      { "Key": "daily-report", "HandlerKey": "report", "Cron": "0 0 2 * * *", "TimeZoneId": "Asia/Shanghai" }
    ]
  }
}
```

也可从仓库根目录运行 `dotnet run --project samples/JobOrbit.Sample.Worker -f net10.0`。仓库 [Worker 配置](samples/JobOrbit.Sample.Worker/appsettings.json) 演示旧版 `Scheduler` 节。若在刚才的 PowerShell 会话中设置过 `JobOrbit__...` 环境变量，请为该示例另开干净的终端，避免同时绑定两套配置。

## 扫描与注册

| 方式 | 用法 | 适用情况 |
| --- | --- | --- |
| 自动发现 | `builder.AddJobOrbit()` | 默认扫描宿主程序集中的具体非泛型任务、中间件和自定义时间规则 |
| 固定处理器标识 | `[JobHandler("report")]` | 类重命名后仍可解析已有任务。省略特性时使用类名 |
| 特性声明计划 | `[JobHandler("report", Cron = "0 0 2 * * *", TimeZoneId = "Asia/Shanghai")]` | 同时创建 Key 为 `report` 的任务，也可换成 `IntervalSeconds = 60` |
| 排除单个类型 | `[JobOrbitIgnore]` | 排除基于反射的自动发现，仍可显式注册 |
| 发现类库 | `builder.AddJobOrbit().AddJobsFromAssemblies(typeof(ReportJob).Assembly)` | 已引用模块按程序集扫描，重复传入只处理一次 |
| 手动注册 | `builder.AddJobOrbit().AddJob<ReportJob>("report")` | 配合 `Scan.Enabled=false`，适用于需要明确控制注册范围的项目 |

处理器注册只决定“由谁执行”。`Jobs`、带计划的特性、`AddStartupJob` 和面板决定“有哪些任务”。每个任务可以有多个触发器。只有处理器、没有任务声明时，面板的处理器列表可选它，但任务列表不会自动生成记录。

**插件式项目**可只扫描已部署的业务类库。

```json
{
  "JobOrbit": {
    "Scan": {
      "Enabled": true,
      "IncludeApplication": false,
      "Assemblies": ["Company.Orders", "Company.Reporting"]
    }
  }
}
```

程序集列表使用简单名称，项目需引用这些程序集。不要传 DLL 路径或完整程序集限定名。`IScheduledJob`、`IScheduledJob<T>` 和 `IJobExecutionMiddleware` 按作用域解析，`ICustomTriggerRule` 为单例。业务依赖如 DbContext、客户端或仓储仍由宿主注册。

**完全手动控制**时，关闭扫描并使用下面的注册链替换原来的 `builder.AddJobOrbit()`。同一宿主只注册一个调度器。

```csharp
builder.AddJobOrbit()
    .AddJob<ReportJob>("report")
    .AddStartupJob(new JobDefinition("daily-report", "report"),
        TriggerDefinition.Daily("0 0 2 * * *", "Asia/Shanghai"));
```

只引用 `JobOrbit.Core` 的项目也可使用 `builder.Services.AddJobOrbit()` 搭配上述链。手工入口默认不扫描。请勿把同一启动任务 Key 同时写入特性、配置和代码。启动时先验证整批新增定义与依赖关系，全部通过后一次提交。

## 调度场景

### 定时报表、接口轮询与业务事件

下面是可以替换 Web 示例中 `Jobs` 的一组任务，均复用 `report` 处理器。请按实际业务换成自己的处理器。示例刻意把“业务任务 Key”和“处理器 Key”分开，便于一个实现服务多个计划。

```json
{
  "JobOrbit": {
    "Jobs": [
      {
        "Key": "finance.close",
        "Name": "工作日结算",
        "HandlerKey": "report",
        "Group": "finance",
        "Owner": "财务平台",
        "Tags": ["结算", "日报"],
        "Priority": 8,
        "PayloadJson": "{\"region\":\"east\"}",
        "Concurrency": "DisallowConcurrent",
        "TimeoutSeconds": 900,
        "Retry": { "MaxAttempts": 3, "InitialDelaySeconds": 5, "MaxDelaySeconds": 60, "JitterRatio": 0.15 },
        "Trigger": {
          "Kind": "Cron",
          "Cron": "0 30 17 * * *",
          "TimeZoneId": "Asia/Shanghai",
          "Misfire": "FireLatest",
          "Calendar": {
            "Workdays": true,
            "Holidays": ["2027-01-01"],
            "ExtraWorkdays": ["2027-01-09"],
            "Excluded": ["2027-01-15"],
            "Open": "08:00:00",
            "Close": "18:00:00"
          }
        }
      },
      {
        "Key": "finance.notify",
        "HandlerKey": "report",
        "Trigger": { "Kind": "AfterSuccess", "EventKey": "finance.close" }
      },
      {
        "Key": "order.receipt",
        "HandlerKey": "report",
        "Trigger": { "Kind": "Event", "EventKey": "order.paid" }
      },
      {
        "Key": "inventory.check",
        "HandlerKey": "report",
        "Trigger": { "Kind": "FixedDelay", "IntervalSeconds": 120 }
      },
      { "Key": "support.manual", "HandlerKey": "report" }
    ]
  }
}
```

- `finance.close` 按当地日历在 17:30 执行。节假日、调休和排除日期仅作示例，需自行维护。排除日期优先。为使周末补班生效，Cron 星期字段应允许该日。
- `finance.notify` 在上游任务成功后触发。多个前置条件、并行分支和汇合用「工作流」编排。发布前检查节点关联的任务与入口，发布后用运行实例追踪每个节点。
- `order.receipt` 由业务系统发布 `order.paid` 触发。`inventory.check` 每次执行结束后再等两分钟。`support.manual` 没有时间计划，可手动执行，之后也能添加触发器。

### 在业务代码中触发

通过构造函数注入 `IScheduler scheduler`。以下片段分别用于业务事件消费、手动执行与增加第二条触发规则。请在初始化成功后调用。下面的 `eventId` 和 `requestId` 来自业务方，同一笔请求重试必须复用原值。

```csharp
// 业务事件。一个事件可能命中多个已启用的任务。
var executionIds = await scheduler.PublishEventAsync("order.paid", eventId, ct);

// 已知任务 ID 时可以直接触发，此处用 Key 查找示例任务。
var manual = (await scheduler.ListJobsAsync(ct)).Single(j => j.Definition.Key == "support.manual");
var executionId = await scheduler.TriggerNowAsync(manual.Id, requestId, ct);
var execution = await scheduler.GetExecutionAsync(executionId, ct);

// 仅在首次配置时执行一次，避免创建重复规则。
await scheduler.AddTriggerAsync(manual.Id, TriggerDefinition.OnEvent("support.retry"), ct);
```

如需在租户开通时创建全新任务，可调用 `await scheduler.RegisterAsync(new JobDefinition("tenant-42", "report"), TriggerDefinition.Daily("0 0 2 * * *"), ct)`。返回的 `JobRecord.Id` 用于后续增加规则。请为并发的开通请求设计唯一 Key，并处理重复注册。不要直接修改存储表。

### 在 C# 中按处理器类型预约

使用源码版 `builder.AddJobOrbit()` 自动扫描处理器，在业务服务中注入 `IScheduler scheduler`。初始化完成后即可按类型调用，无需提前到面板创建任务或查询任务 ID。处理器须实现 `IScheduledJob` 或 `IScheduledJob<TResult>`，建议通过 `[JobHandler("orders.expire")]` 指定跨版本稳定的标识。以下代码使用示例中的 `ExpireUnpaidOrder` 和 `CheckPayment`，两种预约方式选择一种即可。

**按订单截止时间预约**。订单创建时记录 `createdAtUtc` 和 `Guid` 类型的 `orderId`。即使下单消息经队列中转或重投，支付窗口仍从订单创建时开始计算。

```csharp
var executionId = await scheduler.ScheduleAtAsync<ExpireUnpaidOrder>(
    createdAtUtc.AddMinutes(30), new CheckPayment(orderId), requestId: orderId, ct: ct);
```

**按相对延迟预约**。下单后立即调用时，也可以从发起预约的时刻开始计时。

```csharp
var executionId = await scheduler.ScheduleAfterAsync<ExpireUnpaidOrder>(
    TimeSpan.FromMinutes(30), new CheckPayment(orderId), requestId: orderId, ct: ct);
```

**支付成功后撤销预约**。在支付回调中先提交订单的已支付状态，再取出下单时保存的 `executionId`。

```csharp
await scheduler.CancelExecutionAsync(executionId, ct);
```

- 两种预约都返回执行 ID。默认按处理器标识共用一个任务定义，首次创建与首笔预约原子提交。每个订单只新增一条执行记录，业务参数保存在独立快照中。处理器内通过 `context.GetPayload<CheckPayment>()` 取回参数。可指定 `jobKey` 区分不同业务。
- 同一任务的两种预约共用请求去重范围，同一个 `requestId` 返回原执行 ID，不会更新截止时间。省略时每次新建。若同一订单允许多次独立预约，为不同业务动作或不同支付轮次分配不同的请求标识。
- 相对延迟支持 1 秒至 3650 天之间的整数秒。绝对时间接受带偏移量的 `DateTimeOffset`，已过期的请求保留原计划时刻并尽快派发。自动预约不受手动执行开关影响，仍受任务状态、并发策略、派发开关和容量限制。容量不足时抛出 `SchedulerValidationException`，业务方可按原请求标识重试。
- 生产环境建议在同一业务事务中写入订单和待投递消息，再由可靠投递程序调用 `ScheduleAtAsync`。保存返回的执行 ID，支付完成后撤销预约。调度存储需要持久化，处理器也应从业务数据库重新读取订单，只有状态仍为待支付且已到期才能关闭。以条件更新或事务保证付款和关单互斥，避免因并发、重试或消息迟到误关已付款订单。

### 在 C# 中创建定时计划

`ScheduleAsync<TJob>` 返回任务记录，支持所有 `TriggerDefinition` 类型。示例中的 `DemoStep` 是已注册的处理器。每个计划使用独立的任务标识，重复声明相同计划不会重置执行次数、游标或暂停状态。与已有处理器、参数或规则冲突时会拒绝覆盖，需显式调用更新接口。

```csharp
var report = await scheduler.ScheduleAsync<DemoStep>("report.daily",
    TriggerDefinition.Daily("0 0 9 * * *", "Asia/Shanghai") with { Calendar = new(Workdays: true) },
    name: "工作日早报", group: "报表", ct: ct);
await scheduler.ScheduleAsync<DemoStep>("stock.snapshot",
    TriggerDefinition.Rate(TimeSpan.FromMinutes(5)), ct: ct);
await scheduler.ScheduleAsync<DemoStep>("orders.pull",
    TriggerDefinition.Delay(TimeSpan.FromSeconds(20)), ct: ct);
await scheduler.ScheduleAsync<DemoStep>("report.once", TriggerDefinition.Once(reportAtUtc), ct: ct);
await scheduler.ScheduleAsync<DemoStep>("pack", TriggerDefinition.OnEvent("order.paid"), ct: ct);
await scheduler.ScheduleAsync<DemoStep>("notify", TriggerDefinition.AfterSuccess("pack"), ct: ct);
await scheduler.PublishEventAsync("order.paid", eventId, ct);

// 使用任务 ID 管理生命周期，也可以用 AddTriggerAsync 为同一任务添加多条规则。
await scheduler.SetJobStatusAsync(report.Id, JobStatus.Paused, ct);
await scheduler.SetJobStatusAsync(report.Id, JobStatus.Active, ct);
```

如需指定优先级、重试、超时和并发策略，可使用下方的 `RegisterAsync` 或通过 `AddStartupJob` 提前配置同名任务。若同一个处理器类型绑定了多个不同标识，请显式使用 `JobDefinition` 指定处理器。

### 在管理面板或按任务 ID 延迟执行一次

例如下单 30 分钟后检查订单状态、导入完成 10 秒后通知下游，或在 2 小时后生成报告。先注册好处理器和任务，任务可以没有触发器。每次预约只生成一条执行记录，原有 Cron 和其他规则照常运行。

打开「任务调度 → 延迟计划 → 新建延迟计划」，选择「延迟提醒 · demo.reminder」，点击「30 秒」并确认创建。可通过临时参数 `{"message":"检查订单支付状态"}` 自定义提醒内容。也可以从「任务管理」的执行弹窗中选择「延迟执行」，单位支持秒、分钟、小时和天。

#### 单次 HTTP 预约

启用[内置 HTTP 处理器](#http-任务)后，具有全局范围和执行权限的用户可在「新建延迟计划 → HTTP 请求」直接填写预约名称、延迟时长、请求方法、地址、Query 参数、请求头及请求体。可先用示例的默认地址和 GET 预约 30 秒后的检查。提交时只校验配置，到期再发送，失败不自动重试。需要多次尝试时，请创建配置了重试策略的普通 HTTP 任务，再选择「已有任务」预约。

管理接口为 `POST /scheduler/api/http/run-after`，使用登录会话和防伪令牌，遵守只读模式和手动执行开关。请求包含 `delaySeconds`、非空 GUID `requestId`、序列化后的 HTTP 请求配置 `payloadJson` 和可选的 `name`（最多 80 字）。同一笔提交重试时复用 `requestId`，新预约请更换标识。见 [scheduler.http](samples/JobOrbit.Sample.WebApi/scheduler.http)。

C# 业务调用可直接使用已注册的 `HttpJob`。下面的 `orderId` 是订单的 GUID，接收端也应按业务标识幂等处理。

```csharp
var executionId = await scheduler.ScheduleAfterAsync<HttpJob>(
    TimeSpan.FromMinutes(30),
    new {
        method = "POST", url = "https://api.example.org/orders/check",
        body = new { orderId }, saveResponse = false
    },
    requestId: orderId, ct: ct);
```

未指定 `jobKey` 的 `ScheduleAfterAsync<HttpJob>`、`ScheduleAtAsync<HttpJob>` 和面板中的独立 HTTP 预约共用默认分组的 `joborbit.http.delayed`。首次受理时自动创建，任务定义不保存请求参数。该任务可在「任务管理」统一暂停和恢复，暂停期间到期的预约会跳过。单笔取消请在「延迟计划」打开详情。预约名称会显示在列表和历史中，请勿填入敏感数据。每笔请求配置单独加密，使用持久化存储时请同时保留宿主数据保护密钥。面板默认不记录响应正文。

「延迟计划」把手动预约、C# 业务预约和仍有下次时间的单次触发器按计划时间从近到远排列。同一任务的多笔订单各占一行。可按任务、来源、执行 ID、请求 ID 或触发器 ID 筛选。示例把订单 ID 作为请求 ID，因此可以直接粘贴订单 ID 定位。时间按浏览器本地时区显示，倒计时以服务器时间校准，在可见页面本地更新，不轮询数据库。计划时间是最早应执行的时刻，实际启动时间还受并发、容量和派发开关影响。

「任务管理」里的预约数量可以跳转到该任务的待执行计划。打开预约详情可确认取消单笔预约，单次触发器请到「触发器」管理。到期派发或取消后条目自动移出，实际结果可在「执行历史」查看。接口 `GET /scheduler/api/delayed-plans` 支持 `page`、`pageSize`（默认 15，最大 100）、`jobId`、`source`（`manual`、`scheduled`、`once`）和 `search`。返回的 `nowUtc` 和每行 `scheduledAtUtc` 可用于计算剩余时间。完整请求见 [scheduler.http](samples/JobOrbit.Sample.WebApi/scheduler.http)。

业务代码可以直接使用注入的 `IScheduler`。假设 `jobId` 是已启用的订单检查任务，`requestId` 是为这次检查保存的唯一请求标识。

```csharp
var executionId = await scheduler.TriggerAfterAsync(
    jobId, TimeSpan.FromMinutes(30),
    requestId: requestId,
    payloadJson: System.Text.Json.JsonSerializer.Serialize(new { orderId = "A1024" }),
    ct: ct);

// 受理后即可返回业务响应。可将执行标识保存到订单，供查询和取消使用。
var reservation = await scheduler.GetExecutionAsync(executionId, ct);
var dueAtUtc = reservation?.ScheduledAtUtc;

// 订单先完成支付时，可在支付回调里取消尚未到期的预约。
// await scheduler.CancelExecutionAsync(executionId, ct);
```

- 把 `TimeSpan.FromMinutes(30)` 换成 `TimeSpan.FromSeconds(10)`、`TimeSpan.FromHours(2)` 或 `TimeSpan.FromDays(1)` 即可改变等待时长。按服务端受理时刻起算，支持 1 秒到 3650 天之间的整数秒，1 天按 24 小时计算。
- 同一任务的立即执行和延迟执行共用手动请求标识。同一笔请求重试需复用 `requestId`，返回原执行 ID，不会推迟原计划。省略标识时每次调用都会新建预约。临时参数只覆盖本次执行快照。
- 预约期间状态为 `Delayed`，占用未完成执行名额，不占用工作线程。到期才按当前并发策略入队、跳过或替换。届时任务已暂停或删除会记录为跳过。全局暂停派发时已到期的执行留在就绪队列。实际开始时间还受并发和限流影响。
- 首次延迟只应用一次。失败后按任务重试策略处理，同一执行 ID 可能有多次尝试，业务处理器仍需保证幂等。取消请求的 `ct` 只停止调用方等待，已受理的预约需按执行 ID 取消。
- MySQL 持久化原计划时间，进程重启后恢复等待，停机期间到期的预约在恢复后进入正常调度。内存模式下进程退出即丢失。若需要每次完成后再等一段时间循环执行，可使用 `FixedDelay` 触发器。

管理面板默认接口为 `POST /scheduler/api/jobs/{jobId}/run-after`，使用已登录会话和防伪请求头，要求 `execute` 权限及任务所属分组的访问权限。关闭「允许手动执行」后不能新增预约。请求体中的 `delaySeconds` 以秒为单位，接口返回 `executionId`。

```json
{
  "delaySeconds": 1800,
  "requestId": "873a1db7-fc86-4207-b434-ddfb12581c4c",
  "payloadJson": "{\"orderId\":\"A1024\"}"
}
```

### 触发规则速查

启动任务的 `Cron`、`IntervalSeconds`、`Trigger` 三选一，也可全部省略。快捷的 `IntervalSeconds` 等价于 `FixedRate`。下表列出完整 `Trigger` 对象中的 `Kind` 和配套字段。

| Kind | 关键字段 | 使用场景 |
| --- | --- | --- |
| `Once` | `StartAtUtc`，如 `2028-01-01T00:00:00Z` | 到指定时间执行一次 |
| `Cron` | `Cron`、`TimeZoneId` | 自然日、周、月或每隔若干秒 |
| `FixedRate` | `IntervalSeconds`，可选 `StartAtUtc` | 依计划时间推进，执行慢时留意积压 |
| `FixedDelay` | `IntervalSeconds` | 完成后再等待，适合串行拉取 |
| `Event` | `EventKey` | 业务事件驱动 |
| `AfterSuccess` | `EventKey` 写上游任务 Key | 上一步成功后执行 |
| `Custom` | `CustomKey`、可选 `CustomConfigJson` | 实现 `ICustomTriggerRule`，参考[每月最后一个工作日示例](samples/JobOrbit.Sample.WebApi/LastWeekdayTriggerRule.cs) |

Cron 使用五段（分、时、日、月、周）或六段（首段为秒）。`0 */5 * * * *` 表示每 5 分钟的第 0 秒，`0 0 9 * * 1-5` 表示周一至周五 09:00。日期与星期同时限定时需要同时满足。快捷 Cron 默认 `Asia/Shanghai`，完整 `Trigger` 默认 `UTC`，建议显式指定业务时区，并在触发器编辑页核对中文说明与随后 5 个时间点。

- `StartAtUtc` 包含起点，`EndAtUtc` 不包含终点。`MaxFires=0` 不限制触发次数。`IntervalSeconds` 取 1～315360000。
- `MisfireThreshold` 控制多久算错过计划。`Misfire` 可选 `Skip` 跳过、`FireOnce` 补一次（默认）、`FireLatest` 补最近一次、`FireAll` 全补、`FireLimited` 按 `CatchUpLimit` 限制补偿（默认 10，范围 1～1000）。长时间停机后使用全补要留意下游容量。
- 在「补跑管理」选择「按触发器时间段补跑」，可预览 Cron 或固定频率规则在 31 天内的计划点，包含起止时刻。预览可以选择未来时间，不会产生执行记录。面板显示前 100 个时间点，匹配数超过 10,000 时显示计数下限。
- 实际补跑只接受结束时间不晚于当前时间的历史区间，每批最多 100 个计划点。运行中跳过、替换运行中任务两种并发策略每批仅允许 1 个计划点。修改规则或范围后需要重新预览。补跑也会重新执行已成功的时间点，提交前请确认业务操作可重复。

### 并发、重试与执行结果

| 参数 | 默认值与含义 |
| --- | --- |
| `Key` / `HandlerKey` | 任务标识唯一且不可变。省略处理器时沿用任务 Key。标识和事件名仅使用英文字母、数字、点、短横线、下划线和冒号，最长 128 个字符 |
| `Name` / `Group` / `Owner` / `Tags` | 名称最长 200，分组默认 `default`，负责人最长 100，标签最多 20 个、每个最长 32 |
| `Priority` | 默认 0，可选 0～10。开启优先级调度时优先处理高优先级就绪任务 |
| `Concurrency` | 默认 `DisallowConcurrent`，同一任务最多一个活动工作线程。`QueueIfRunning` 排队，`SkipIfRunning` 遇到未完成执行则跳过，`ReplaceRunning` 请求取消后等待调度，`AllowConcurrent` 使用全局可用容量，`LimitedConcurrent` 配合 `MaxConcurrency`（1～1024） |
| `TimeoutSeconds` | 默认 1800，范围 1～86400。处理器应将令牌传给异步 I/O，取消不会强行终止不响应令牌的业务代码 |
| `Retry` | 默认最多 3 次，包含首次。初始延迟 5 秒，指数退避，上限 300 秒，抖动比例 0.15。`MaxAttempts=1` 关闭自动重试 |
| `Alerts` | 可按任务覆盖 `Enabled`、`AfterFailures`、`NoSuccessMinutes`、`DelaySeconds`、`Channel`、静默时段与时区。通道名需已在宿主定义 |

JobOrbit 按至少一次执行设计。处理器可能在外部已经成功写入、调度结果尚未提交时中断。对扣款、发券、通知等副作用使用业务唯一键或执行 ID 做幂等校验。重试共享执行 ID，`context.Attempt` 从 1 开始递增。

实现 `IScheduledJob<TResult>` 时直接返回结果。实现 `IScheduledJob` 时可调用 `context.Journal.Log("已校验数据")`、`Report(60)`、`SetResult("完成")` 或 `SetJsonResult(new { rows = 42 })`。执行详情按尝试显示报告，每次最多保留 64 条业务日志，每条最多 512 字符，结果正文上限 16384 字符。请避免在正文中写入密钥和个人信息。

## HTTP 任务

示例已注册 `http` 处理器。在「任务管理 → 新建任务」选择「HTTP 请求 · http」，默认的 `GET http://127.0.0.1:5080/` 可直接验证。保存后可手动执行，也可以在任务行点击「触发器」添加定时计划。

新入口通过 `JobOrbit:Http:AllowedOrigins` 配置，使用手工入口时可以调用 `.AddHttpJob("https://api.example.org")`。示例通过上述来源数组配置，修改后重启宿主生效。每项包含协议、主机和可选端口，该来源下的所有路径均可访问。处理器不会自动跟随重定向。

API 客户端可以将以下对象序列化为 `JobDefinition.PayloadJson`，并将 `HandlerKey` 设为 `http`。

```json
{
  "method": "POST",
  "url": "https://api.example.org/report",
  "headers": { "Accept": "application/json" },
  "contentType": "application/json",
  "body": { "period": "daily" }
}
```

- 支持 GET、HEAD、POST、PUT、PATCH 和 DELETE。GET 与 HEAD 通过查询参数传值。其余方法可选 JSON、纯文本、URL 编码表单或 XML 请求体。
- 默认 HTTP 2xx 表示成功，配置响应字段后还要通过业务条件检查。超时、重试与取消沿用任务策略。下游可按请求头 `X-EventScheduler-Execution-Id` 对同一执行的多次尝试去重。
- 任务配置仍会持久化，请勿填写明文密钥或密码。执行详情展示脱敏后的实际请求。新的 HTTP 执行快照使用宿主的数据保护密钥加密原始请求参数，部署时须持久化密钥环。详见[请求记录与重放](docs/任务管理与运维.md)。默认在每次执行尝试中记录文本或 JSON 响应。涉及敏感数据时，请关闭「记录响应正文」或设置 `saveResponse: false`。

### 带凭据的定时请求

下例演示将任务定义与密钥分开管理。请先把示例域名替换为实际服务。`JobOrbit` 下放入下列配置，通过环境变量 `JobOrbit__HttpCredentials__reportApi__Value` 注入 Bearer 令牌。`HttpCredentials` 与 `Http` 同级。

```json
{
  "JobOrbit": {
    "Http": { "AllowedOrigins": ["https://api.example.org"] },
    "HttpCredentials": {
      "reportApi": {
        "Type": "Bearer",
        "JobKey": "report.dispatch",
        "Method": "POST",
        "Url": "https://api.example.org/report"
      }
    },
    "SensitiveFields": ["memberPhone", "accountNumber"]
  }
}
```

任务 Key 使用 `report.dispatch`，处理器选择 `http`。下面是参数对象。通过 `Jobs` 声明时请将对象序列化为字符串写入 `PayloadJson`，在管理面板可直接使用表单。

```json
{
  "method": "POST",
  "url": "https://api.example.org/report",
  "authType": "Bearer",
  "credential": "reportApi",
  "contentType": "application/json",
  "body": { "date": "${yesterday}", "run": "${executionId}" },
  "requestTimeoutSeconds": 20,
  "successPath": "data.code",
  "successValue": "0",
  "retryStatuses": [429, 502, 503, 504],
  "retryNetwork": true,
  "retryTimeout": true,
  "retryBusiness": false,
  "saveResponse": false
}
```

凭据别名仅允许字母、数字、短横线和下划线。请求方法、任务 Key、来源与路径须匹配，使用 HTTPS 或回环地址。`Basic` 的值为 `用户名:密码`，`Bearer` 填令牌本身，`ApiKeyHeader` 和 `ApiKeyQuery` 另需配置 `Name`。请求模板可使用 `${today}`、`${yesterday}`、`${scheduledTime}`、`${jobKey}`、`${jobId}`、`${executionId}`。状态码满足条件后才验证业务字段，实际重试仍受任务最大尝试次数限制。「测试请求」会访问真实目标。

## 配置参考

以下配置路径均相对于 `JobOrbit`，只有 `ConnectionStrings` 和 `Logging` 位于根节点。示例中的小片段用于合并到同一份配置，避免在一个 JSON 对象里写多个同名节。环境变量使用双下划线分层，如 `JobOrbit__MaxWorkers=12`、`JobOrbit__Jobs__0__HandlerKey=report`。

**生效顺序**　`builder.AddJobOrbit()` 会使用宿主合并后的配置。兼容旧的 `Scheduler` 节，两节同时存在时拒绝启动。存储、程序集、工作线程总数、面板路径等在启动时固定。管理员保存的运行策略通过存储提交，优先于启动默认值。更改配置文件后重启宿主，已有覆盖时还需在「系统配置」恢复相应默认值。内存模式的在线配置随进程退出丢失，MySQL 保存覆盖和最近 10 次变更。

### 存储与主备

`Storage.Provider` 默认为 `Auto`，有连接字符串时使用 MySQL，否则使用内存。Web 源码示例明确指定了 `Memory`。需要可靠恢复的环境建议明确指定 `MySql`，以便连接串缺失时能立即发现问题。优先读取 `Storage.ConnectionString`，其次按 `Storage.ConnectionStringName` 读取根节点的命名连接。旧节的默认连接名为 `Scheduler`。

```json
{
  "ConnectionStrings": { "JobOrbit": "" },
  "JobOrbit": {
    "Storage": {
      "Provider": "MySql",
      "ConnectionStringName": "JobOrbit",
      "Schema": {
        "Mode": "Auto",
        "CommandTimeoutSeconds": 120,
        "NodeName": "orders-01",
        "HeartbeatSeconds": 10,
        "WaitForOwner": false
      }
    }
  }
}
```

先创建数据库，通过 `ConnectionStrings__JobOrbit` 注入带库名的连接字符串。以下选项仅在 MySQL 模式下有实际作用。

| `Storage.Schema` 下的键 | 默认值 | 说明 |
| --- | --- | --- |
| `Mode` | `Auto` | 连接 MySQL 8.0.16+ 的已有库，自动建表或升级到版本 8。由 DBA 管理结构时先完成迁移，再使用 `Validate` 只校验 |
| `CommandTimeoutSeconds` | 120 | 结构操作命令超时，1～3600 秒 |
| `NodeName` | 机器名与进程 ID | 最长 128 个字符，主备分开命名，不要包含连接信息 |
| `HeartbeatSeconds` | 0 | 0 关闭调度心跳，最大 300 秒。启用后可在节点管理中检查运行状态 |
| `WaitForOwner` | `false` | 同一数据库只允许一个调度所有者。开启后，在启动阶段等候当前所有者释放独占锁 |
| `MaxRecoveryExecutions` | 0 | 仅 MySQL，0 不额外限制。大于 0 时先检查未完成执行数。超限则记录错误、释放锁并保留全部原记录，核对内存预算和上限后重新启动 |

**容器部署**　主备使用同一调度库、相同版本的处理器和兼容的 Data Protection 应用标识及密钥环。分别挂载各自的管理员目录和工作日志目录。备机等待时不要把它当作就绪的 API 节点。切换后，原进程的实时日志不会同步给新节点。结构升级前备份数据库和密钥环，先在副本验证，详细步骤见[配置与数据库升级](docs/配置与数据库升级.md)。

### 用 Docker 验证持久化

在仓库根目录启动本地示例库。以下连接参数与仓库的 Compose 示例匹配，仅用于隔离的本地环境。首次管理员密码按[快速运行](#快速运行)设置。

```powershell
docker compose up -d --wait
$env:JobOrbit__Storage__Provider = 'MySql'
$env:ConnectionStrings__JobOrbit = 'Server=127.0.0.1;Port=3307;Database=event_scheduler;User ID=scheduler;Password=local-scheduler-only;SslMode=Preferred;'
dotnet run --project samples/JobOrbit.Sample.WebApi -f net10.0
```

Docker 只创建空库，组件负责表结构。另一 Worker 示例 `dotnet run --project samples/JobOrbit.Sample.Worker -f net10.0`，同一 MySQL 数据库不能同时启动两个调度所有者。[scheduler.http](samples/JobOrbit.Sample.WebApi/scheduler.http) 演示如何使用内置会话和防伪令牌。

### 管理面板与认证

| 参数 | 使用说明 |
| --- | --- |
| `Dashboard.Enabled`、`Path`、`Title` | 面板开关、无末尾斜杠的挂载路径和页面标题，如 `/ops/jobs`。请访问 `/ops/jobs/` |
| `Dashboard.ReadOnly` | 设为 `true` 限制管理写操作，已配置的调度仍会运行 |
| `Dashboard.SetupTheme` | 登录与首装默认 `Dark`，也可设为 `Light`。进入面板后在右上角调色板切换五套浅色或两套深色主题（夜航蓝、松影青），按浏览器和挂载路径保存偏好 |
| `Authentication.Mode` | 整合包默认 `Internal`。使用 `Host` 时需配置宿主策略及 `Dashboard.AuthorizationPolicy` |
| `Authentication.Username`、`Password` | 初始超级管理员，示例账号 `admin`，密码 8～256 位。初始密码仅用于首次创建账号 |
| `Authentication.DataDirectory` | 管理员私有目录的绝对路径。放在静态目录以外，仅给服务账号必要权限 |
| `Authentication.SessionMinutes` | 会话默认 480 分钟，范围 1～10080 |
| `Authentication.AutoInitialize` | 默认 `false`，首装需管理员确认。开启后无人值守初始化，登录要求仍有效 |
| `DataProtectionApplicationName` | 宿主数据保护应用标识。迁移原有加密数据时沿用旧标识和密钥 |
| `Scan.Enabled`、`Scan.IncludeApplication`、`Scan.Assemblies` | 默认启用并扫描宿主，可追加已部署类库的简单名称 |
| `Http.Enabled`、`Http.AllowedOrigins` | 配置了允许来源时默认开启。修改来源后重启。`HttpCredentials` 与 `SensitiveFields` 见 [HTTP 任务](#http-任务) |
| `WorkLogDirectory` | 启动日志归档的绝对路径。内置身份模式默认复用管理员私有目录 |

### 调度性能与执行保护

| 参数 | 默认值 | 作用 |
| --- | --- | --- |
| `MaxWorkers` | 8 | 1～1024，决定启动时工作线程总量和在线并发上限的最大值 |
| `DispatchEnabled` / `ManualRunsEnabled` | 均为 `true` | 分别控制派发和手动执行。暂停派发时保留排队任务 |
| `PriorityEnabled` / `NotificationsEnabled` | 均为 `true` | 控制优先级和对外通知。关闭外发仍可查站内告警 |
| `WorkerGroups` | 空 | 分组设置 `MaxConcurrency` 与 `ReservedWorkers`，预留总数须小于 `MaxWorkers` |
| `PendingLimit` / `SkipOnOverflow` | 0 / `false` | 限制未完成执行数，0 不限。选择超限时是否留下跳过记录 |
| `DispatchesPerSecond` | 0 | 每秒最多派发次数，0 不限，最大 100000 |
| `PauseAfterFailures` | 0 | 连续失败后自动暂停的次数，0 关闭 |
| `DrainTimeoutSeconds` | 0 | 停机宽限时间，0～3600 秒。还需配合宿主关闭超时 |
| `CommandCapacity` | 2048 | 命令队列容量，最大 1000000 |
| `WaitForStartup` | `true` | 普通 Worker 等待调度器就绪，启动校验失败会向调用方报告。设为 `false` 时宿主先启动，调度器在后台恢复。内置管理面板始终后台恢复 |
| `CommandBatchSize` / `DueBatchSize` | 各 64 | 每轮处理的命令数和到期记录数，范围 1～4096 |
| `MisfireThreshold` / `MaxClockWait` | `00:00:30` / `00:01:00` | 错过计划阈值与本地时钟校准最长等待 |
| `ExecutionLogCapacity` | 300 | 当前节点保留的实时日志条数，1～5000。可在线修改 |

### 宿主隔离与重启

Web 示例使用后台恢复，未完成执行上限为 10,000，示例切到 MySQL 时恢复上限同为 10,000。这是演示配置。生产环境应结合任务参数大小、处理器内存占用和下游并发能力设置上限。记录条数不能代替内存预算。调整在线排队上限时，也要检查下次启动的恢复上限。

调度器恢复完成前，宿主能响应自己的请求。依赖调度的业务应等待其就绪并传递取消令牌，通过 `GetSnapshotAsync` 确认可用。开库失败或运行中出现提交结果不确定时，不要把预约当作成功。记录业务请求 ID，在核实存储状态后复用该 ID 重试。JobOrbit 遇到运行时基础设施故障会停止接单和派发，记录工作日志，不修改整个进程的后台异常策略。后台恢复模式可让其他宿主服务继续运行，显式同步等待启动时仍会向启动方报告失败。

MySQL 使用恢复索引读取未完成记录，保留原计划时间。停机期间到期的预约按批次受理，已运行但未确认完成的记录按中断和重试策略处理。业务操作需要幂等。若任务代码可能耗尽内存、调用不受控的本地库或长期阻塞，建议把执行器部署到独立进程并限制资源。同进程调度无法隔离操作系统终止、进程级故障或内存耗尽。

**示例**　订单同步需要优先取得两个槽位，大批量报表最多占一个槽位。

```json
{
  "JobOrbit": {
    "MaxWorkers": 8,
    "WorkerGroups": {
      "orders": { "MaxConcurrency": 5, "ReservedWorkers": 2 },
      "reports": { "MaxConcurrency": 1, "ReservedWorkers": 0 }
    },
    "DispatchesPerSecond": 20,
    "PendingLimit": 1000,
    "PauseAfterFailures": 5,
    "DrainTimeoutSeconds": 30,
    "ExecutionLogCapacity": 1000
  }
}
```

### 告警与清理

`AlertAfterFailures` 默认 1，`AlertCooldownMinutes` 默认 15。`SlowExecutionSeconds`、`AlertQueueThreshold`、`AlertDelaySeconds`、`AlertNoSuccessMinutes` 默认 0，分别对应慢任务、队列积压、调度延迟和长时间无成功。`QuietStart` 与 `QuietEnd` 需成对设置，`AlertTimeZone` 默认 `Asia/Shanghai`。

```json
{
  "JobOrbit": {
    "AlertAfterFailures": 3,
    "AlertCooldownMinutes": 30,
    "SlowExecutionSeconds": 120,
    "AlertQueueThreshold": 200,
    "AlertDelaySeconds": 60,
    "QuietStart": "23:00:00",
    "QuietEnd": "07:00:00",
    "Channels": [
      { "Name": "ops", "Kind": "Webhook", "Address": "https://alerts.example.org/jobs", "Enabled": false }
    ]
  }
}
```

`Channels` 支持 `Webhook`、`WeCom`、`Feishu`、`DingTalk` 和 `Email`。名称应唯一，`JobKey` 或 `Owner` 可用于匹配目标。邮件使用 `Address`、`Port`（默认 587）、`Username`、`Secret`、`Sender`、`Recipient`。旧的单通道 `AlertWebhook` 仍可用。示例渠道默认关闭，实际地址和凭据由安全配置注入。

**数据维护**　默认不自动清理。下面的配置会删除过期数据。启用前请先在「数据维护」核对各表的数据量，使用手动清理预览确认时间范围和影响条数。在线保留策略有独立的版本，恢复调度默认值不会覆盖它。

```json
{
  "JobOrbit": {
    "HistoryRetentionDays": 90,
    "Retention": {
      "Success": 30, "Failure": 90, "DeadLetter": 180, "Other": 30,
      "Logs": 14, "Audit": 180, "Alerts": 60
    },
    "MaintenanceIntervalHours": 24,
    "ArchiveHistory": true
  }
}
```

保留天数范围为 0～36500。`HistoryRetentionDays` 为未单独指定的执行类别提供默认值。分类显式设为 0 可停用该类清理。`DeadLetter` 只清理已解决的死信。`Logs` 针对持久化的执行日志，与实时窗口和启动日志相互独立。`ArchiveHistory` 默认关闭，开启后删除前保存执行副本，仍需规划归档空间。自动清理间隔为 1～168 小时，默认 24 小时。

## 工作日志

按要回答的问题选择入口。三类日志的存储和权限不同。

| 要查看的内容 | 在哪里看 | 保留方式 |
| --- | --- | --- |
| 扫描到哪些程序集、处理器和触发器，服务何时就绪 | 节点管理 → 工作日志 | 当前节点的启动时间线，启用本地归档后可切换最近 10 次启动 |
| 每次尝试的开始、运行、结果和耗时 | 底部状态栏 → 查看全部，或侧栏「实时日志」 | 服务端进程内最近 N 条事件，刷新和重连恢复，重启清空 |
| 处理器写出的业务日志、进度、请求、结果和错误摘要 | 运行中任务或执行历史 → 详情 | 运行中查看实时报告，结束后随执行历史保存，受存储方式与清理策略约束 |

### 启动过程

工作日志为每次启动生成独立 ID，按顺序记录时间、阶段、级别、说明和可测量步骤的耗时。可按启动批次、阶段、关键字筛选。通过已登录面板的 `GET /scheduler/api/work-log` 查看同样的数据。自定义挂载路径时同步替换路径前缀。需要全局范围和查看权限，并具有管理员或审计权限。

1. **配置与扫描**　检查调度上限、HTTP 来源数量、扫描的程序集、跳过的重复项、排除类型和新增类型数量。
2. **注册与计划**　检查稳定 Key 到处理器类型的映射、执行中间件、自定义规则、特性或配置声明的启动任务。
3. **面板与存储**　检查认证方式、初始化等待、开启存储、实际发生的结构校验与迁移步骤、载入的任务和规则数量。
4. **恢复与就绪**　检查运行策略、历史任务缺少处理器的警告、未完成记录恢复、Worker 启动和最终状态。存储打开失败时按异常类型记录重试，避免打印连接字符串。

调度器接入宿主 `ILogger` 后会补发容器构建前的记录。事件名 `JobOrbitStartup`，事件 ID `1300`。可以在宿主的 `Logging.LogLevel` 中为 `JobOrbit.SchedulerEngine` 设置 `Information`。也可通过依赖注入获取 `JobOrbitWorkLog`，调用 `Current()` 或 `Recent()`。极早发生的配置解析、宿主构建错误仍需检查宿主输出。

内置管理模式默认在账号目录中写入 `joborbit-startup.json`。Worker 或宿主认证模式按需设置 `JobOrbit:WorkLogDirectory`，例如 Linux 的 `/var/lib/joborbit/orders-01` 或 Windows 的 `D:\JobOrbit\orders-01`。每个实例使用独立目录，每次启动至多保留 512 条，超限保留开头和最新步骤并报告省略数。目录不可写时仍可查看当前进程的启动记录。归档只记录启动摘要。

### 实时执行日志

访问 [本地实时日志页](http://127.0.0.1:5080/scheduler/#/live-log) 或点击底栏「查看全部」。时间按浏览器本地时区显示，短任务在同一批推送内也保留多个阶段。

```text
[09:30:00.031] 开始执行「订单复核」…
[09:30:00.034] 正在执行「订单复核」…
[09:30:00.418] 「订单复核」执行完成，耗时 387 毫秒
[09:30:02.267] 「库存同步」执行超时，耗时 2.1 秒，等待重试
```

- 桌面端按时间、执行阶段、任务、耗时、尝试次数和执行 ID 分列显示。默认使用 30px 紧凑行距，也可切换为 40px 舒适行距。浏览器记住个人选择，手机上每条日志分两行显示。
- 支持搜索任务名、Key 和执行 ID，按阶段筛选，暂停自动跟随，点击右侧短 ID 聚焦同一次执行。暂停跟随仅停止自动滚动，仍接收新数据。容量较大时可向上加载更早记录。
- 每次尝试独立计时，排队与重试退避不计入。失败、超时、取消和中断分别显示。进程异常退出后发现的中断不推算耗时。没有真正进入执行的排队任务可在「运行中任务」检查。
- 管理员在「系统配置 → 引擎参数 → 实时执行日志保留条数」保存即可在线生效，默认 300，允许 1～5000。一次正常尝试通常占三条。缩小容量立即淘汰最早事件，扩大容量只为后续事件腾出空间。**容量按当前节点共享**，分组用户只收到执行时和当前分组都可见的记录。
- 底栏、日志页与列表复用 `api/changes` 事件流。首次握手恢复可见窗口，后续只追加增量。重连、容量改变或需要重新同步时替换窗口。不会为这批实时事件单独建表，也不会向底栏发送任务参数、请求体、结果或原始异常。

## 运维与排障

### 常用操作

- **版本管理**　修改任务前查看历史版本，核对处理器、并发、重试和参数差异。回滚前确认旧处理器和依赖仍可用，操作不会撤销已经发生的业务副作用。
- **排查慢任务**　从运行概览查看分钟、小时和天粒度任务量、耗时趋势和长期慢任务，点击关联图表进入带条件的执行历史。结合计划时间、开始时间和每次尝试耗时，区分排队和执行慢。
- **定位失败**　先在实时日志筛选异常，再到执行历史核对同一执行的请求和结果。排除下游错误后再选择重放或处理死信。示例中用 `demo.log` 处理器、任务参数 `{"fail":true}` 可在隔离环境演示重试。
- **代理与子路径**　保留挂载目录的尾斜杠、静态资源和 `auth`、`api` 子路由。允许 SSE 持续传输，禁用响应缓冲，读取超时应大于心跳间隔。`#/history`、`#/live-log` 等由浏览器解析，刷新时只请求面板入口。
- **程序化访问**　内置认证使用会话及写操作防伪令牌。参见 [scheduler.http](samples/JobOrbit.Sample.WebApi/scheduler.http)。集成宿主身份时按 [Dashboard 集成方案](docs/Dashboard集成方案.md) 配置授权策略、分组与操作权限。

### 常见问题

| 现象 | 优先检查 |
| --- | --- |
| 服务在等待首次确认 | 登录管理面板并确认首装。无人值守环境检查 `AutoInitialize` 与账号目录挂载 |
| 改了初始密码仍无法登录 | 已有管理员使用保存的密码。检查实例、环境和私有目录，避免覆盖原有账号文件 |
| 看得到处理器却没有任务 | 检查是否声明了计划或任务。工作日志中分别搜索处理器 Key 和任务 Key |
| 配置中的任务修改未生效 | 启动任务按 Key 创建一次，已有任务请在面板修改并检查版本记录 |
| 到点没执行 | 核对任务和触发器是否暂停、时区、日历、错过策略、派发开关、槽位和组限额 |
| MySQL 启动失败 | 检查连接名、库是否存在、结构模式、授权、版本与其他实例是否持有锁 |
| 页面刷新丢失日志 | 区分浏览器刷新与宿主重启，核对当前节点、用户分组、容量和筛选条件 |
| 一直提示推送重连 | 在浏览器网络面板检查 `api/changes` 是否持续返回 `text/event-stream`，再检查登录状态和代理缓冲 |
| HTTP 任务无法使用凭据 | 检查来源白名单、凭据别名、目标路径、方法、任务 Key 和密钥提供程序 |
| 需要独立调试前端 | 在 `src/JobOrbit.Dashboard/ClientApp` 执行 `npm ci` 和 `npm run dev`，固定访问 [本地预览](http://127.0.0.1:5174/)。[开发代理](src/JobOrbit.Dashboard/ClientApp/vite.config.ts) 默认连接本机 `5080` 端口，可在同目录的 `.env.development.local` 用 `JOBORBIT_API_PORT` 覆盖后端端口 |

更多示例和故障处理见[任务管理与运维](docs/任务管理与运维.md)、[接入与运维](docs/接入与运维.md)、[技术方案](docs/技术方案.md)。

## 构建与升级

### 升级到 1.4.0

将直接引用的 JobOrbit 包一并更新到 1.4.0。MySQL 仍使用第 8 版表结构。启用延迟预约后，旧版本无法识别新增的 `Delayed` 状态。回退前请先处理所有待执行预约并备份数据库。如果从 1.1.0 升级且项目自行构造 `RuntimeSettings`，请在初始化时设置必填属性 `Policy`、`PolicyDefaults` 和 `Revisions`。

### 从旧源码升级

将项目引用、命名空间和扩展方法改为 `JobOrbit.*`、`AddJobOrbit`、`AddJobOrbitDashboard`、`MapJobOrbitDashboard` 和 `MapJobOrbitAdmin`。新入口也兼容旧的 `Scheduler` 节，原有表结构和 `X-EventScheduler-Execution-Id` 请求头保持兼容。指标和追踪的源名称改为 `JobOrbit`。

如使用原示例的持久化数据，请保留原 Data Protection 密钥环。示例宿主支持通过 `JobOrbit__DataProtectionApplicationName` 指定原应用标识。旧版按默认内容根目录隔离时，使用原目录的绝对路径并保留末尾目录分隔符。自建宿主请沿用原有的应用标识。

### 本地打包

完整打包需 .NET 11 SDK 和两个版本的运行时。脚本将验证两个框架，并在打包时检查双目标。

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build.ps1
```

Linux/macOS 运行 `bash scripts/build.sh`。脚本构建 Solution、运行测试、输出 `artifacts/*.nupkg`。Dashboard 的 MSBuild Target 自动执行 npm install（首次）或 npm ci（已有锁文件）、vue-tsc、Vite，然后将 dist 资源嵌入 DLL。不要在未生成前端产物时跳过此步骤。首次在线构建生成 package-lock.json，维护者应提交锁文件，此后使用 npm ci。

设置 `ES_TEST_MYSQL` 为专用测试库连接字符串可附加真实 MySQL 测试。CI 配置含 Node、SDK、MySQL。不要在生产数据库运行测试。

### 模块

| 模块 | 说明 |
|---|---|
| [JobOrbit.AspNetCore](src/JobOrbit.AspNetCore) | Web 整合包，提供自动注册、配置、存储与嵌入式管理面板 |
| [JobOrbit.Abstractions](https://www.nuget.org/packages/JobOrbit.Abstractions) | 公共模型和接口 |
| [JobOrbit.Core](https://www.nuget.org/packages/JobOrbit.Core) | 调度引擎、内存存储、触发器、Worker、指标 |
| [JobOrbit.Persistence.MySql](https://www.nuget.org/packages/JobOrbit.Persistence.MySql) | 配置注册、MySQL 持久化与迁移 |
| [JobOrbit.AdminApi](https://www.nuget.org/packages/JobOrbit.AdminApi) | 可单独接入的管理 API，不含前端 |
| [JobOrbit.Dashboard](https://www.nuget.org/packages/JobOrbit.Dashboard) | 内嵌 Vue/HYS-UI 管理面板，支持内置登录、首次初始化、防伪和只读模式 |
| samples | Web 宿主和 Worker 示例 |
| tests | 调度、配置、Dashboard、MySQL 测试 |

查看[迭代部署与验收](docs/迭代部署与验收.md)，了解当前管理 API 变更、授权、通知、分类清理、工作流和主备配置。查看[迭代方案与实施清单](docs/迭代方案与实施清单.md)，按版本和模块查阅功能状态、剩余工作及验收要点。

[技术方案](docs/技术方案.md) · [配置与数据库升级](docs/配置与数据库升级.md) · [管理面板](docs/Dashboard集成方案.md) · [测试与验收](docs/测试与验收.md) · [交付检查记录](docs/交付检查记录.md)
