# JobOrbit · 任务轨道

[![观看 JobOrbit 宣传片《一笔订单的轨道》，时长 52 秒](docs/media/joborbit.webp)](docs/media/joborbit.mp4)

[观看《一笔订单的轨道》（中文旁白，52 秒）](docs/media/joborbit.mp4) · 从下单到发货，看 JobOrbit 如何识别重复事件、编排并行任务、自动重试和切换主备节点。

JobOrbit 是运行在 .NET 10 / .NET 11 宿主中的任务调度器。它把时间计划、业务事件、工作流和执行记录放在一起管理。任务可调用 C# 处理器或 HTTP 接口。内嵌管理面板提供中文 Cron 编辑器、执行详情、版本回滚、负载巡检和实时进度。

**JobOrbit 1.5.0** 支持在 C# 中创建定时任务和延迟预约，也可以在管理面板预约 HTTP 请求、查看倒计时和取消计划。本版支持按需添加示例任务，默认管理入口改为 `/job-orbit/`。已有项目请先阅读[升级说明](#升级到-150)。

> **当前开发分支**新增[预约与事件可靠投递](#预约与事件可靠投递)、[HTTP 自动重试](#http-自动重试)、[重启保护](#宿主隔离与重启)和[空闲归档与日志保留](#空闲归档与日志保留)。以下标注“源码”的接口需要引用本仓库项目。使用 MySQL 前请先查看[第 9 版迁移说明](docs/配置与数据库升级.md)。

[快速运行](#快速运行) · [Web 接入](#web-接入) · [Worker 接入](#worker-接入) · [扫描与注册](#扫描与注册) · [C# 调度入门](#代码调度入门) · [定时任务](#定时任务示例) · [延迟任务](#延迟任务示例) · [调度场景](#调度场景) · [HTTP 任务](#http-任务) · [配置参考](#配置参考) · [工作日志](#工作日志) · [实时执行日志](#实时执行日志) · [运维与排障](#运维与排障) · [构建与升级](#构建与升级)

## 快速运行

| 你要做的事 | 推荐入口 | 需要准备 |
| --- | --- | --- |
| 先在本机体验控制台 | [WebApi 源码示例](samples/JobOrbit.Sample.WebApi) | .NET SDK、Node.js 22.12+、自设管理员密码 |
| 首次安装时体验部分任务 | [选择示例任务](#首次安装时选择示例任务) | 使用当前源码的内置登录，默认不选 |
| 用 C# 写一个定时计划和一次延迟提醒 | [可直接运行的 Worker](#代码调度入门) | .NET SDK 和 NuGet.org 上的 1.5.0 包 |
| 在已有 ASP.NET Core 应用中调度 | `JobOrbit.AspNetCore` | 引用一个整合包，注册服务并映射面板 |
| 在后台进程或容器中调度 | `JobOrbit.Persistence.MySql` | Generic Host，可选 MySQL，无需浏览器 |
| 只需内存队列、手工注册 | `JobOrbit.Core` | 已有 .NET 宿主 |
| 进程重启后恢复计划和历史 | [MySQL 配置](#存储与主备) | 已存在的专用数据库，首次初始化时建表 |
| 只需调用现有 HTTP 接口 | [内置 HTTP 处理器](#http-任务) | 配置目标来源，在面板中填写请求 |
| 查为什么任务没有加载 | [启动工作日志](#工作日志) | 控制台「资源监控 → 工作日志」或宿主日志 |

### 从源码运行 Web 示例

在仓库根目录使用 PowerShell 7。以下命令选择 .NET 10，在 .NET 11 SDK 环境可将 `net10.0` 换成 `net11.0`。首次构建会还原 NuGet 和 npm 依赖，使用已构建的 NuGet 包无需安装 Node.js。

```powershell
$env:JobOrbit__Authentication__Password = Read-Host '首次管理员密码，8 至 256 位' -MaskInput
dotnet run --project samples/JobOrbit.Sample.WebApi -f net10.0
```

1. 打开 [管理面板](http://127.0.0.1:5080/job-orbit/)，使用 `admin` 和刚才输入的密码登录。已有账号文件时，使用先前保存的密码。
2. 首次安装时可按需[选择示例任务](#首次安装时选择示例任务)，再点击「开始初始化」。示例默认使用内存，配置 MySQL 后会看到连接、版本校验、建表或迁移等步骤。完成后进入控制台。
3. 打开「资源监控 → 工作日志」，搜索 `demo.log`，确认处理器注册成功。
4. 在「任务管理」新建任务，标识填 `demo-minute`，处理器选 `demo.log`。在触发器页签用可视化编辑器选择每分钟运行，核对中文说明和未来 5 次时间再保存。
5. 点击任务行的执行图标，从底栏「查看全部」进入实时日志页。在「执行历史」打开详情，可以看到进度、日志和返回结果。内存模式关闭进程后不会保留业务数据。

要体验 NuGet.org 上的 1.4.0，可运行 `dotnet run --project samples/JobOrbit.Sample.NuGet`，然后打开 [5081 示例](http://127.0.0.1:5081/)。示例仅在本机自动登录，跳过内置账号的首次初始化。

### 用示例演示订单超时和定时任务

以下场景使用 1.4.0 新增的调度接口。想快速查看全部结果，可以直接运行独立演示，约 8 秒后自动退出。演示使用独立内存宿主，不占用 Web 端口，也不会修改现有数据库。

```powershell
dotnet run --project samples/JobOrbit.Sample.WebApi -f net10.0 -- --demo
```

在源码 Web 示例中，首次安装时勾选需要的入口，或在「任务管理 → 添加示例任务」中补选。每个选中的示例会同时创建一条触发器，可从任务列表查看下次执行时间。也可以点击执行图标选择「立即执行」，在「执行历史 → 详情」查看结果。

| 演示入口 | 操作和预期结果 |
| --- | --- |
| 下单 · 超时未支付自动取消 | 每分钟创建一笔模拟订单，共 3 笔。每笔单独预约 30 秒后检查。在「延迟计划」粘贴订单 ID 查看倒计时，到期仍未付款会自动取消 |
| 付款 · 撤销超时检查 | 每 45 秒创建一笔独立订单并立即支付，共 3 笔。若要给特定订单付款，手动执行时勾选「使用临时参数」并填入 `{"orderId":"上一笔结果中的订单 GUID"}`。支付成功后，撤销该笔到期检查 |
| 查询最近订单 | 每 30 秒查询最近 20 笔订单，共 6 次 |
| 订单到期检查 | 每 40 秒复查最近 20 笔中的待支付订单，共 6 次。单笔预约仍在各自的截止时间执行 |
| 创建定时任务与事件示例 | 15 秒后执行一次，创建 7 种触发规则，模拟付款并预约 5 秒后的提醒。观察打包与发货通知、固定频率和固定延迟的差异 |
| 自定义消息提醒 | 每 30 秒发送模拟提醒，共 3 次。也可在「延迟计划」中单独预约 |

下单时可用临时参数 `{"timeoutSeconds":1800}` 演示完整的 30 分钟支付窗口。为方便观察，命令行演示将窗口缩短到 3 秒。示例订单保存在进程内，即使调度器使用 MySQL，重启也不会恢复这些模拟订单。示例不会调用真实支付、物流或通知服务。

「订单到期检查」和「自定义消息提醒」可以在首装时预建，也会在首次执行相应业务预约时按需创建。重复运行定时演示会再次发布付款事件和预约提醒，已完成的一次性任务与已达到三次上限的高频规则不会重复创建。

示例源码包括 [订单和支付回调](samples/JobOrbit.Sample.WebApi/Scenarios/Orders.cs)、[调度场景](samples/JobOrbit.Sample.WebApi/Scenarios/SchedulingScenarios.cs) 和 [命令行演示](samples/JobOrbit.Sample.WebApi/Scenarios/ScenarioRunner.cs)。

### 从 NuGet.org 安装

ASP.NET Core 项目只需直接引用 [JobOrbit.AspNetCore](https://www.nuget.org/packages/JobOrbit.AspNetCore/1.5.0)。已有 Generic Host 的 Worker 项目可直接引用 [JobOrbit.Persistence.MySql](https://www.nuget.org/packages/JobOrbit.Persistence.MySql/1.5.0)。请将直接引用的 JobOrbit 包保持在同一版本。

```shell
dotnet add package JobOrbit.AspNetCore --version 1.5.0
```

### 安装本地包

先按[构建与升级](#构建与升级)生成六个相同版本的包。在新项目目录执行下面的命令，将 `$feed` 改为实际存放 `.nupkg` 的目录。保留原有包源以还原第三方依赖。

```powershell
$feed = 'D:\packages\joborbit'
dotnet add package JobOrbit.AspNetCore --version 1.5.0 --no-restore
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
      "Path": "/job-orbit",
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

进入 `/job-orbit/` 完成首次确认。在「任务管理」能看到 `minute-report`。启动任务按 Key 创建，已有记录会保留面板上的修改、暂停和删除状态。要让内存改为 MySQL，记得将上面的 `Storage.Provider` 一起改为 `MySql`。

### 自定义管理路径

当前源码和两个 Web 示例的管理入口是 `/job-orbit/`。要改为 `/ops/tasks/`，把以下配置合并到宿主的 `appsettings.json`，保留已有的认证和存储配置。重启后访问 `/ops/tasks/`，例如本机源码示例的 `http://127.0.0.1:5080/ops/tasks/`。

```json
{
  "JobOrbit": {
    "Dashboard": {
      "Path": "/ops/tasks"
    }
  }
}
```

也可用环境变量 `JobOrbit__Dashboard__Path` 覆盖。当前源码接受有无尾斜杠两种写法，浏览器访问时会自动补齐。登录、初始化、管理 API、静态资源和实时推送都跟随该前缀。使用反向代理时一并更新转发规则和书签。

NuGet.org 已发布的 1.4.0 默认仍是 `/scheduler/`，使用该版本时请显式配置 `"Path": "/job-orbit"`，配置值末尾不加斜杠。[NuGet 独立示例](samples/JobOrbit.Sample.NuGet/appsettings.json) 已设置此值。

内置登录的默认账号目录按应用、环境和挂载路径区分。当前源码从旧默认路径切换到新默认路径时，如果新目录没有账号，会沿用同一应用和环境的旧默认账号目录。自定义路径前若要继续使用原账号和首装记录，请将 `JobOrbit:Authentication:DataDirectory` 固定为原私有目录的绝对路径。服务重启后需要重新登录。

### 登录与初始化

- 内置模式保留一个超级管理员，可在初始化后创建其他用户。首次映射面板时创建 `administrator.json`，保存账号、角色、密码哈希和安装标记。默认目录为服务账号的本地应用数据目录下的 `JobOrbit/<实例标识>`，由应用名、环境名和挂载路径区分。可用 `Authentication.DataDirectory` 指定绝对路径。
- 创建账号后可以移除初始密码。修改配置中的初始密码不会重置已有账号。点击右上角头像，选择「修改密码」即可在当前页弹窗中完成改密，保存后该账号的其他会话将失效。在同一菜单中选择「退出登录」并确认后会撤销当前会话，重启进程后需要重新登录。
- 首装确认前不派发任务，已登录的管理 API 返回 503。初始化通过 SSE 实时推送，页面逐步回放实际记录，点击「跳过动画」可查看最新状态。刷新可重新连接，关闭浏览器不会取消后台工作。
- 首装成功后重启自动恢复。无人值守部署可设 `Authentication.AutoInitialize=true`。即使使用已有数据库，新安装目录也会进入首次确认流程。请保留账号目录和 Data Protection 密钥环，两者用途不同。
- 只需后台调度时，省略 `app.MapJobOrbit()` 或关闭 `Dashboard.Enabled`。需要复用已有宿主账号、分组权限时，显式设置 `Authentication.Mode=Host`，并配置宿主认证与授权策略。此模式由宿主控制访问并自动启动，详见[面板集成](docs/Dashboard集成方案.md)。

### 用户管理与角色

使用初始超级管理员登录，打开 **系统管理 → 用户管理 → 新建用户**，填写账号、初始密码和确认密码，选择一个角色。新建时默认选择只读用户。账号不区分大小写，可用 1 至 64 位中文、字母、数字和 `._-@`，密码长度为 8 至 256 位。

| 内置角色 | 可执行的操作 |
| --- | --- |
| 只读用户 | 查看任务、执行历史、实时日志和资源监控 |
| 调度操作员 | 在查看基础上执行、取消、预约、重放和补跑，处理死信 |
| 任务维护员 | 在调度操作员基础上维护任务、触发器、分组和工作流，可导入和导出任务 |
| 审计员 | 查看运行数据、系统配置、工作日志和审计记录，可导出执行记录 |
| 系统管理员 | 管理调度和系统配置，可删除任务、维护数据及查看审计，无用户管理权限 |
| 超级管理员 | 初始账号专属，拥有全部权限，包括首次初始化和用户管理 |

- 用户管理仅在内置认证且面板可写时对超级管理员开放。各角色覆盖所有任务分组。要按分组授权，可选择宿主认证模式。
- 使用行内操作调整角色、重置密码或停用账号。保存后该用户的现有会话全部失效，其他账号和正在运行的任务不受影响。重新启用后需重新登录。超级管理员只能通过右上角的「修改密码」修改自己的密码。
- 为保留审计中的身份关联，离职用户可停用，账号名仍保留。每个私有目录支持 200 个额外账号，每人最多 32 个并发会话。账号文件与调度存储独立，原单账号文件可直接升级。请持久化并保护该目录，避免多进程共享写入。多副本如需统一管理账号，可使用宿主认证。

### 用户操作审计

进入 **系统管理 → 操作审计**（`#/audit`）查看内置账号的登录成功、登录失败、退出登录、修改密码和启动初始化事件。修改密码失败也会记录。登录失败时的账号是请求中尝试使用的账号，不能视作已验证身份。通过宿主认证时，宿主的登录和退出流程仍由宿主记录。

- 管理操作和认证事件可查看操作 IP、浏览器、操作系统、设备类型及成功或失败的原因。点击行查看完整信息。使用操作人、操作名称、对象 ID 和日期范围筛选，每次最多返回最近 100 条匹配记录。有导出权限时可保存为 JSON。
- IP 取自宿主解析后的连接地址。反向代理部署请在面板路由前由宿主配置可信代理转发，组件不直接信任客户端提交的转发头。设备及浏览器由客户端声明推断，只作排查线索。旧记录不补造来源。
- 审计表沿用「数据维护 → 保留策略 → 操作审计」的清理周期。首装前在内存暂存最多 128 条认证事件，建表后批量写入。队列满、存储故障或首装未完成就退出进程可能造成记录缺失。审计写入异常会在工作日志中提示，认证流程不无限等待。

### 首次安装时选择示例任务

从 1.5.0 起，使用内置登录且首次手动初始化时，管理员可以在「开始初始化」前打开 **初始化示例任务**。默认关闭，直接开始只会加载宿主声明的任务和原有数据。

打开后按需勾选，也可全选。确认按钮会显示选中数量。关闭开关会清空本次选择。初始化记录实时显示创建和保留的数量，同名已有任务及回收站中的任务均保留原状。

| 内置示例 | 何时执行 | 可以观察什么 |
| --- | --- | --- |
| 订单金额汇总 | 每 30 秒执行一次，共 3 次 | 4 笔模拟订单的总额和平均金额 |
| 延迟提醒 | 10 秒后触发一次，预约 30 秒后的提醒 | 「延迟计划」里的倒计时和取消操作 |
| 库存预警 | 每分钟一次，共 3 次 | 低于安全库存的模拟商品 |
| 队列巡检 | 每轮结束后等 30 秒，共 3 次 | 等待、运行、延迟执行数量与工作线程上限 |
| 工作日早报 | 上海时间周一至周五 09:00 | Cron 与工作日日历生成的下次计划时间 |

内置示例无需访问外部服务。源码 Web 示例还提供 6 个[订单和调度演示入口](#用示例演示订单超时和定时任务)。宿主也可以通过 `builder.Services.AddSingleton(new InitializationSample(...))` 提供自己的可选任务，参见 [SchedulingScenarios.cs](samples/JobOrbit.Sample.WebApi/Scenarios/SchedulingScenarios.cs)。需要无条件加载的业务任务仍用 `Jobs` 或 `AddStartupJob` 声明。

### 初始化后补选示例任务

在「任务管理」点击「添加示例任务」，按分组勾选需要的示例，或点击「全选可添加项」。每次最多添加 100 项。确认后新任务立即启用，带触发器的任务会按各自规则执行。此功能需要任务编辑权限，只读面板不显示入口。

源码版会在同一事务中创建示例及对应的触发器。多个窗口同时提交也只会创建一份。宿主自行注册的 `InitializationSample` 可以显式传入 `TriggerDefinition`，省略时仍为手动任务。

旧版示例若从未配置触发器，且仍处于启用状态、任务定义与目录一致，可勾选标有「补建触发器」的项目。补建保留原任务 ID、版本和执行历史。已暂停、已修改或在回收站中的任务，以及已有规则、曾删除规则或已达到执行次数上限的任务均不会自动重建。需要重新执行时，仍可手动运行或到「触发器」调整规则。

- **自动首装**设置 `Authentication.AutoInitialize=true` 时跳过选择，默认不创建示例。宿主认证和普通 Worker 也不会自动导入内置示例。
- **重启恢复**使用 MySQL 时以数据库为准，不会重新创建、覆盖或启用已暂停的任务。使用内置账号和内存存储时，本地安装记录会记住首装和后续补选的示例标识。重启后按原定义重建，运行历史、暂停状态和手动修改随进程退出而丢失。宿主认证配合内存存储时没有本地安装记录。
- **重新体验首装**可为独立测试进程指定全新的 `JobOrbit__Authentication__DataDirectory` 绝对路径、初始账号和密码，并将 `JobOrbit__Storage__Provider` 设为 `Memory`。保留原账号目录和数据库。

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

### 代码调度入门

下面的示例使用 JobOrbit 1.5.0。先看业务需要保存哪个标识，再选择调用方式。

| 业务需求 | 调用方式 | 返回值与后续操作 |
| --- | --- | --- |
| [每天出报表、每隔一段时间同步库存](#定时任务示例) | `ScheduleAsync<TJob>` 配合 `Daily`、`Rate` 或 `Delay` | 返回 `JobRecord`，用 `job.Id` 管理任务和触发器 |
| [在指定时刻执行一次上线检查](#指定时间执行一次) | `ScheduleAsync<TJob>` 配合 `Once` | 返回带单次触发器的任务，可单独调整规则 |
| [导入后等 10 秒、签收后等 2 天](#延迟任务示例) | `ScheduleAfterAsync<TJob>` | 返回 `Guid` 类型的执行 ID，用它查询或取消这一笔 |
| [下单后 30 分钟未支付就关单](#订单超时与支付撤销) | `ScheduleAtAsync<TJob>` 传入订单原始截止时间 | 返回执行 ID，付款后撤销到期检查 |
| [给已有任务临时加跑一次](#给已有任务加跑一次) | `TriggerAfterAsync` 传入任务 ID | 返回新的执行 ID，保留原有调度规则 |
| [延迟调用 HTTP 接口](#单次-http-预约) | `ScheduleAfterAsync<HttpJob>` | 返回执行 ID，请求到期时发送 |

#### 用一个 Worker 跑起来

在装有 .NET 10 或 11 SDK 的环境中创建一个 Worker。这里用内存存储，无需创建 MySQL 数据库，也不占用 Web 端口。

```shell
dotnet new worker -n OrbitDemo
cd OrbitDemo
dotnet add package JobOrbit.Persistence.MySql --version 1.5.0
```

用下面的完整代码替换 `Program.cs`，再执行 `dotnet run`。一个处理器可以同时服务周期计划和单笔预约，每次执行都从自己的快照中读取参数。

```csharp
using JobOrbit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Configuration["JobOrbit:Storage:Provider"] = "Memory";
builder.AddJobOrbit();

using var host = builder.Build();
await host.StartAsync();
var scheduler = host.Services.GetRequiredService<IScheduler>();
var ct = host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

var inventory = await scheduler.ScheduleAsync<NoticeJob>(
    "inventory.snapshot",
    TriggerDefinition.Rate(TimeSpan.FromSeconds(2)) with { MaxFires = 3 },
    new Notice("采集库存快照"), name: "库存采样", group: "仓储", ct: ct);

var reminderId = await scheduler.ScheduleAfterAsync<NoticeJob>(
    TimeSpan.FromSeconds(5), new Notice("提醒仓管员核对库存"), ct: ct);
Console.WriteLine($"任务 ID {inventory.Id}，提醒执行 ID {reminderId}");

// 在这里插入下文的调度片段。
await host.WaitForShutdownAsync();

/// <summary>传给 NoticeJob 的业务参数，随当次执行保存。</summary>
/// <param name="Text">本次要输出的提醒内容。</param>
public sealed record Notice(string Text);

/// <summary>由宿主自动发现，演示如何读取参数并将处理结果写入执行历史。</summary>
[JobHandler("demo.notice")]
public sealed class NoticeJob : IScheduledJob<string>
{
    /// <summary>输出本次计划时间和提醒内容，方便对照不同规则的执行节奏。</summary>
    /// <param name="context">包含计划时间、任务标识和本次参数的执行上下文。</param>
    /// <param name="cancellationToken">任务取消或超时时收到的信号。</param>
    /// <returns>保存在执行报告中的提醒文本。</returns>
    public ValueTask<string> ExecuteWithResultAsync(
        JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var notice = context.GetPayload<Notice>();
        Console.WriteLine($"{context.ScheduledAtUtc:HH:mm:ss} UTC  {context.JobKey}  {notice.Text}");
        return ValueTask.FromResult(notice.Text);
    }
}
```

正常情况下，在第 2、4、6 秒看到三次「采集库存快照」，第 5 秒只出现一次「提醒仓管员核对库存」。输出的是计划时间，实际启动可能稍晚。按 Ctrl+C 停止。处理器只打印消息并返回结果，接入业务时可通过构造函数注入库存服务或消息客户端。

**已有 Web 或 Worker 项目**可在业务服务中直接注入 `IScheduler scheduler`，将方法的 `CancellationToken` 传给 `ct`。在宿主完成初始化后调用即可。下文使用 `NoticeJob` 的片段都可以插入上面的注释位置。使用内置登录的 Web 项目请先完成[首次初始化](#登录与初始化)。

### 定时任务示例

#### 工作日早报、每周盘点和每月结算

`Daily` 可以传入任意受支持的 Cron 规则。以下均按上海时间计算。工作日早报用日历过滤，周末补班也能触发。周报和月报直接按星期或日期触发。

```csharp
var morning = await scheduler.ScheduleAsync<NoticeJob>(
    "report.morning",
    TriggerDefinition.Daily("0 0 9 * * *", "Asia/Shanghai") with
    {
        Calendar = new ScheduleCalendar(Workdays: true,
            Holidays: [new DateOnly(2027, 1, 1)],
            ExtraWorkdays: [new DateOnly(2027, 1, 9)]),
        Misfire = MisfirePolicy.FireLatest
    },
    new Notice("生成工作日早报"), name: "工作日早报", group: "报表", ct: ct);

await scheduler.ScheduleAsync<NoticeJob>(
    "warehouse.weekly", TriggerDefinition.Daily("0 30 17 * * 5", "Asia/Shanghai"),
    new Notice("周五 17:30 盘点仓库"), ct: ct);

await scheduler.ScheduleAsync<NoticeJob>(
    "finance.monthly", TriggerDefinition.Daily("0 15 2 1 * *", "Asia/Shanghai"),
    new Notice("每月 1 日 02:15 汇总上月账单"), ct: ct);

// 查询调度器算出的下次时间，验证日历规则时无需等待一整天。
var rule = (await scheduler.ListTriggersAsync(morning.Id, ct)).Single();
Console.WriteLine($"下次早报 {rule.NextAtUtc:O}");
```

示例中的假期和补班日期请替换成实际业务日历。早报使用 `FireLatest`，停机错过多个计划点时只补最近一次。如果每个账期都必须处理，建议按账期记录处理进度，恢复时核对缺失的账期。

#### 库存快照与串行拉取

`Rate` 按计划时间向后推算，`Delay` 从上一轮结束时开始计时。假设一轮需要 40 秒，两种规则都设为 1 分钟，从 10:00:00 开始且无排队时，下一轮分别计划在 10:01:00 和 10:01:40。

```csharp
await scheduler.ScheduleAsync<NoticeJob>(
    "stock.minute", TriggerDefinition.Rate(TimeSpan.FromMinutes(1)),
    new Notice("采集门店库存"), ct: ct);

await scheduler.ScheduleAsync<NoticeJob>(
    "orders.pull", TriggerDefinition.Delay(TimeSpan.FromMinutes(1)),
    new Notice("拉取供应商订单"), ct: ct);
```

两条规则省略 `start` 时，首轮都要先等一个间隔。只想等待一次就用 [`ScheduleAfterAsync`](#延迟任务示例)。

#### 指定时间执行一次

版本上线前安排一次独立检查，运维人员可以在「触发器」中调整它。使用带偏移量的时间，部署到不同时区的机器时仍指向同一时刻。

```csharp
var goLive = new DateTimeOffset(2030, 6, 1, 20, 0, 0, TimeSpan.FromHours(8));
var check = await scheduler.ScheduleAsync<NoticeJob>(
    "release.20300601.check", TriggerDefinition.Once(goLive.AddMinutes(-15)),
    new Notice("上线前检查依赖服务"), name: "上线检查", ct: ct);
```

把 `goLive` 改成实际发布时间。重复声明相同 `jobKey`、处理器、默认参数和规则时，`ScheduleAsync` 保留原触发次数、进度和暂停状态。若每次重启都重新计算 `UtcNow.AddMinutes(15)`，规则会发生变化并引发冲突。要改时间，用 `UpdateTriggerAsync` 显式修改目标触发器。

#### 付款后打包，打包成功后通知发货

先声明整条依赖链，再发布事件。`OnEvent` 匹配事件名，`AfterSuccess` 填上游**任务标识**。模拟支付时用新 GUID，接入支付回调时改用持久化的支付事件 ID，重复投递复用原值。

```csharp
await scheduler.ScheduleAsync<NoticeJob>(
    "orders.pack", TriggerDefinition.OnEvent("orders.paid"),
    new Notice("收到付款事件，模拟打包"), ct: ct);
await scheduler.ScheduleAsync<NoticeJob>(
    "orders.ship", TriggerDefinition.AfterSuccess("orders.pack"),
    new Notice("打包成功，通知发货"), ct: ct);

var paymentEventId = Guid.NewGuid();
var packingIds = await scheduler.PublishEventAsync("orders.paid", paymentEventId, ct);
```

`PublishEventAsync` 返回本次事件直接触发的执行 ID 列表。事件 ID 用于去重，示例里的文本来自任务默认参数。每笔订单需要携带不同参数时，可使用下面的类型化预约。

### 延迟任务示例

#### 导入后复核、预约前提醒和签收后回访

`ScheduleAfterAsync` 从受理时刻起算。`ScheduleAtAsync` 使用业务系统已确定的截止时间。两者都只预约一次，处理器可以共用，单笔参数互相独立。

```csharp
// 模拟三条独立的业务消息。生产中从已保存的消息读取这些 ID，重投时沿用原值。
var importId = Guid.NewGuid();
var appointmentId = Guid.NewGuid();
var deliveryId = Guid.NewGuid();

var reviewId = await scheduler.ScheduleAfterAsync<NoticeJob>(
    TimeSpan.FromSeconds(10), new Notice($"复核导入批次 {importId}"),
    requestId: importId, jobKey: "imports.review", ct: ct);

// 模拟已确认的预约时间。消息即使晚到，提醒仍以预约时间为准。
var visitAt = DateTimeOffset.UtcNow.AddHours(3);
var visitNoticeId = await scheduler.ScheduleAtAsync<NoticeJob>(
    visitAt.AddHours(-1), new Notice($"预约 {appointmentId} 将在 1 小时后开始"),
    requestId: appointmentId, jobKey: "visits.remind", ct: ct);

var followUpId = await scheduler.ScheduleAfterAsync<NoticeJob>(
    TimeSpan.FromDays(2), new Notice($"回访签收单 {deliveryId}"),
    requestId: deliveryId, jobKey: "delivery.followup", ct: ct);

var reservation = await scheduler.GetExecutionAsync(visitNoticeId, ct);
Console.WriteLine($"提醒状态 {reservation?.Status}，计划时间 {reservation?.ScheduledAtUtc:O}");
```

- **去重**。同一任务的两种预约共用 `requestId` 去重范围。相同请求返回原执行 ID，截止时间保持不变。省略 `requestId` 时，每次调用都会创建新预约。预约改期时，先按原执行 ID 撤销旧提醒，再为新一轮提醒分配新的请求 ID。处理器也应核对最新预约版本，避免已开始的旧提醒误发。
- **时间**。相对延迟支持 1 秒至 3650 天之间的整数秒，1 天按 24 小时计算。绝对时间接受 `DateTimeOffset`。到达调度器时已过期的预约会保留原计划时间并尽快派发。对过期即失效的提醒，应在处理器中检查业务时间。
- **容量**。首次预约会自动创建共享任务，默认使用处理器标识，也可用 `jobKey` 按业务区分。每笔预约只新增执行记录，等待期间不占用工作线程。自动预约受任务状态、派发开关、并发和容量限制，独立于手动执行开关。容量不足会抛出 `SchedulerValidationException`，可在容量恢复后用原请求 ID 重试。

#### 订单超时与支付撤销

下单时间是 10:00，支付窗口为 30 分钟。如果订单消息到 10:08 才被消费，仍应在 10:30 检查。把订单原始创建时间加 30 分钟传给 `ScheduleAtAsync`，这样消息中转不会延长支付窗口。

下面是业务服务中的调用片段。`orderId` 为订单 GUID，`createdAtUtc` 为数据库中的 `DateTimeOffset`。处理器 `ExpireUnpaidOrder` 和参数 `CheckPayment` 的实现见 [Orders.cs](samples/JobOrbit.Sample.WebApi/Scenarios/Orders.cs)。

```csharp
// 下单成功后投递。保存返回的执行 ID，供支付回调使用。
var executionId = await scheduler.ScheduleAtAsync<ExpireUnpaidOrder>(
    createdAtUtc.AddMinutes(30), new CheckPayment(orderId),
    requestId: orderId, ct: ct);
```

```csharp
// 支付回调中先提交已支付状态，再用订单上保存的执行 ID 撤销检查。
var checkResult = await scheduler.CancelExecutionAsync(executionId, ct);
Console.WriteLine($"到期检查状态 {checkResult.Status}");
```

如果到期检查已经开始，取消请求可能晚于业务处理。`ExpireUnpaidOrder` 通过 `context.GetPayload<CheckPayment>()` 取出订单 ID，再读取当前订单。只有订单仍待支付且已到期，才允许关闭。生产中用数据库条件更新或事务保证付款和关单互斥。订单和待投递消息可以在同一事务中写入，由可靠投递程序发起预约。调度记录需要跨重启保留时，使用 [MySQL 存储](#存储与主备)。

**本地复现两种结果**。将 [Orders.cs](samples/JobOrbit.Sample.WebApi/Scenarios/Orders.cs) 复制到入门示例的 `OrbitDemo` 目录，在 `Program.cs` 顶部添加 `using JobOrbit.Sample.Scenarios;`，在 `builder.Build()` 前添加 `builder.Services.AddSingleton<OrderService>();`。把下面的代码放在 `host.WaitForShutdownAsync()` 前，服务内部已包含预约和撤销逻辑。

```csharp
var orders = host.Services.GetRequiredService<OrderService>();
var unpaid = await orders.CreateAsync(Guid.NewGuid(), TimeSpan.FromSeconds(5), ct);
var paid = await orders.CreateAsync(Guid.NewGuid(), TimeSpan.FromSeconds(5), ct);
await orders.PayAsync(paid.OrderId, ct);

// 只为在控制台观察演示结果而等待，实际下单接口在预约受理后就可以返回。
await Task.Delay(TimeSpan.FromSeconds(7), ct);
foreach (var order in orders.Recent())
    Console.WriteLine($"{order.OrderId}  {order.State}");
```

正常情况下第一笔显示「已取消」，第二笔显示「已支付」。省略 `CreateAsync` 的 `timeout` 参数可使用默认的 30 分钟支付窗口。也可直接运行[仓库中的命令行演示](#用示例演示订单超时和定时任务)。

#### 给已有任务加跑一次

假设仓库每天凌晨生成库存报表，今天盘点后还要在两分钟后加跑一次。可以保留每日规则，给这一次执行传入单独的 JSON 参数。

```csharp
var stockReport = await scheduler.ScheduleAsync<NoticeJob>(
    "stock.daily", TriggerDefinition.Daily("0 0 2 * * *", "Asia/Shanghai"),
    new Notice("生成每日库存报表"), ct: ct);

var recountId = Guid.NewGuid();
var extraRunId = await scheduler.TriggerAfterAsync(
    stockReport.Id, TimeSpan.FromMinutes(2), requestId: recountId,
    payloadJson: System.Text.Json.JsonSerializer.Serialize(new Notice("生成盘点差异报表")),
    ct: ct);
```

如果业务系统已经保存了任务 ID，直接传给 `TriggerAfterAsync` 即可。`stockReport.Id` 管理整个任务，`extraRunId` 只对应这次加跑。用 `CancelExecutionAsync(extraRunId, ct)` 撤销加跑，日常报表仍按原计划执行。需要暂停整个任务时才使用 `SetJobStatusAsync(stockReport.Id, JobStatus.Paused, ct)`，恢复时传 `JobStatus.Active`。

#### 单次 HTTP 预约

启用[内置 HTTP 处理器](#http-任务)后，具有全局范围和执行权限的用户可在「新建延迟计划 → HTTP 请求」直接填写预约名称、延迟时长、请求方法、地址、Query 参数、请求头及请求体。可先用示例的默认地址和 GET 预约 30 秒后的检查。提交时校验配置，到期发送。独立预约默认只尝试一次。源码面板可勾选「失败后自动重试」，单独配置本次请求的尝试次数、退避时间和允许重试的失败类型。选「已有任务」时沿用任务配置。

管理接口为 `POST /job-orbit/api/http/run-after`，使用登录会话和防伪令牌，遵守只读模式和手动执行开关。请求包含 `delaySeconds`、非空 GUID `requestId`、序列化后的 HTTP 请求配置 `payloadJson` 和可选的 `name`（最多 80 字）。同一笔提交重试时复用 `requestId`，新预约请更换标识。见 [scheduler.http](samples/JobOrbit.Sample.WebApi/scheduler.http)。

C# 业务调用可直接使用已注册的 `HttpJob`。下面的 `orderId` 是订单的 GUID，接收端也应按业务标识幂等处理。

```csharp
var httpExecutionId = await scheduler.ScheduleAfterAsync<HttpJob>(
    TimeSpan.FromMinutes(30),
    new {
        method = "POST", url = "https://api.example.org/orders/check",
        body = new { orderId }, saveResponse = false
    },
    requestId: orderId, ct: ct);
```

未指定 `jobKey` 的 `ScheduleAfterAsync<HttpJob>`、`ScheduleAtAsync<HttpJob>` 和面板中的独立 HTTP 预约共用默认分组的 `joborbit.http.delayed`。首次受理时自动创建，任务定义不保存请求参数。该任务可在「任务管理」统一暂停和恢复，暂停期间到期的预约会跳过。单笔取消请在「延迟计划」打开详情。预约名称会显示在列表和历史中，请勿填入敏感数据。每笔请求配置单独加密，使用持久化存储时请同时保留宿主数据保护密钥。面板默认不记录响应正文。

### 预约与事件可靠投递

**源码 · 以订单为例**　支付期限从下单成功时起算。业务已经保存待办的场景可直接调用以下接口，进程中断后从业务库取回同一个 `requestId` 和原期限重投。下单和待办需要一起提交时，建议用下一节的事务发件箱。

```csharp
var business = new BusinessReference("order", orderId);
var executionId = await scheduler.ScheduleBusinessAsync<CloseUnpaid>(
    business, createdAtUtc.AddMinutes(30), new { orderId, revision = 1 },
    requestId, "demo.checkout.expire", ct);

var current = await scheduler.GetExecutionAsync(executionId, ct);
if (current is { Status: ExecutionStatus.Delayed })
{
    // 先完成订单侧的期限变更。重复提交同一个命令时要复用命令 ID、预期版本和参数。
    var change = new ReservationCommand(commandId, current.Version, newDueAtUtc, "延长支付期限");
    var receipt = await scheduler.ChangeReservationAsync(executionId, change, ct);
}
```

在「延迟计划」搜索业务类型或业务标识，可对等待中的预约改期或撤销。将命令的新时间设为 `null` 即撤销。单笔最多改期 32 次，记录原因、操作人和前后期限。过期版本将被拒绝，请取最新状态再决定。**改期只调整唤醒时间**，不会修改业务表或替换执行参数。订单版本变化时，应让旧处理器按版本退出，为新版本另投一条新请求，或由处理器读取最新期限重新判断。

#### 事务发件箱和投递对账

使用 MySQL 持久化调度器，目标处理器和任务键保持稳定。每个处理器注册一个发件箱。部署时单独调用 `outbox.EnsureSchemaAsync(ct)` 创建业务库的 `joborbit_outbox`，切勿在下单事务内执行 DDL。

```csharp
builder.AddJobOrbit().UseMySql(schedulerConnection)
    .AddJob<CloseUnpaid>("demo.checkout.expire")
    .AddOutbox<CloseUnpaid>(businessConnection, "demo.checkout.expire",
        orders.NeedsCheckAsync, exposeToDashboard: true);

// 注入 JobOrbitOutbox<CloseUnpaid> outbox。在同一个 MySqlTransaction 中保存订单和待投记录。
await using var tx = await db.BeginTransactionAsync(ct);
await orders.InsertAsync(tx, order, ct);
await outbox.EnqueueAsync(tx, requestId, new("order", order.Id), order.DueAtUtc,
    new { orderId = order.Id, revision = order.Revision }, ct);
await tx.CommitAsync(ct);
```

- 回滚时两者都不会提交。后台每批最多领取 16 条，使用短事务和 60 秒租约。调用调度器时不持有订单事务，确认丢失后复用原请求标识。业务库保存参数明文，建议仅传不含个人信息的业务主键与版本。
- 可传入 `Func<BusinessReference, CancellationToken, Task<bool>>` 判断是否仍需检查。投递前后会核对，已经支付时尝试撤销尚未开始的检查。关单时仍需在业务库原子判断未支付、到期和订单版本。
- `FindAsync(order.Id, ct)` 查该订单的回执，`FindAsync(null, ct)` 列出待核对记录。首次投递失败会退避，连续异常或逾期检查达到 8 次转 `Review`。使用 `RetryAsync(requestId, ct)` 解除人工挂起。只对未确认受理的请求按原 ID 再投，已有执行 ID 的仅重新核对，失败的业务执行仍需单独处理。
- 管理入口默认关闭。设置 `exposeToDashboard: true` 后，全局管理员可在「延迟计划 → 投递对账」查询，重新核对另需执行权限和确认。单次最多显示 100 条，不返回业务参数。
- [Worker 订单示例](samples/JobOrbit.Sample.Worker/Orders/OrderDemo.cs)需设置 `ES_MYSQL` 和 `JOBORBIT_DEMO_ORDERS` 为隔离的调度、业务测试库连接。执行 `dotnet run --project samples/JobOrbit.Sample.Worker -f net10.0 -- --OrderDemo:Verify=true`，约 35 秒后验证一笔未付关单和一笔已付款保护。示例会在测试库创建表并保留演示记录。

#### 可靠业务事件

```csharp
var accepted = await scheduler.PublishReliableEventAsync("order.paid", eventId,
    new { orderId, revision }, ct);
var latest = await scheduler.GetEventDeliveryAsync(eventId, ct);
```

仅允许宿主 C# 调用。事件参数最多 16,384 个 JSON 字符，首次匹配最多 64 个订阅目标。复用事件 ID 时主题和序列化内容必须一致。每个目标分别标记为 `Pending`、`Accepted` 或 `Review`，已入队目标不再补投。容量不足等临时原因最多尝试 8 轮。规则发生变化、无法解密或目标是 HTTP 配置时转人工核对。通过目标的执行 ID 查询业务结果。MySQL 可跨进程恢复，内存模式只在当前存储实例有效。保护待投参数的密钥环要跨重启保留，普通处理器的执行快照仍应避免传入敏感信息。

### 管理面板中的延迟计划

在[源码 Web 示例](#用示例演示订单超时和定时任务)中预建「自定义消息提醒」后，打开「任务调度 → 延迟计划 → 新建延迟计划」，选择「自定义消息提醒 · demo.reminder」，点击「30 秒」并确认创建。可通过临时参数 `{"message":"检查订单支付状态"}` 自定义提醒内容。也可以从「任务管理」的执行弹窗中选择「延迟执行」，单位支持秒、分钟、小时和天。

「延迟计划」把手动预约、C# 业务预约和仍有下次时间的单次触发器按计划时间从近到远排列。同一任务的多笔订单各占一行。可按任务、来源、执行 ID、请求 ID 或触发器 ID 筛选。示例把订单 ID 作为请求 ID，因此可以直接粘贴订单 ID 定位。时间按浏览器本地时区显示，倒计时以服务器时间校准，在可见页面本地更新，不轮询数据库。计划时间是最早应执行的时刻，实际启动时间还受并发、容量和派发开关影响。

「任务管理」里的预约数量可以跳转到该任务的待执行计划。打开预约详情可确认取消单笔预约，单次触发器请到「触发器」管理。到期派发或取消后条目自动移出，实际结果可在「执行历史」查看。接口 `GET /job-orbit/api/delayed-plans` 支持 `page`、`pageSize`（默认 15，最大 100）、`jobId`、`source`（`manual`、`scheduled`、`once`）和 `search`。返回的 `nowUtc` 和每行 `scheduledAtUtc` 可用于计算剩余时间。完整请求见 [scheduler.http](samples/JobOrbit.Sample.WebApi/scheduler.http)。

- 同一任务的立即执行和延迟执行共用手动请求标识。同一笔请求重试需复用 `requestId`，返回原执行 ID，不会推迟原计划。省略标识时每次调用都会新建预约。临时参数只覆盖本次执行快照。
- 预约期间状态为 `Delayed`，占用未完成执行名额，不占用工作线程。到期才按当前并发策略入队、跳过或替换。届时任务已暂停或删除会记录为跳过。全局暂停派发时已到期的执行留在就绪队列。实际开始时间还受并发和限流影响。
- 首次延迟只应用一次。失败后按任务重试策略处理，同一执行 ID 可能有多次尝试，业务处理器仍需保证幂等。取消请求的 `ct` 只停止调用方等待，已受理的预约需按执行 ID 取消。
- MySQL 持久化原计划时间，进程重启后恢复等待，停机期间到期的预约在恢复后进入正常调度。内存模式下进程退出即丢失。若需要每次完成后再等一段时间循环执行，可使用 `FixedDelay` 触发器。

管理面板默认接口为 `POST /job-orbit/api/jobs/{jobId}/run-after`，使用已登录会话和防伪请求头，要求 `execute` 权限及任务所属分组的访问权限。关闭「允许手动执行」后不能新增预约。请求体中的 `delaySeconds` 以秒为单位，接口返回 `executionId`。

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

### HTTP 自动重试

**源码**　普通 HTTP 任务通过任务的 `Retry` 策略控制总次数，独立 HTTP 预约可设置本次的 `reservationRetry`。下面示例仅对暂时性故障重试。先通过宿主的允许列表授权目标地址。

```csharp
await scheduler.ScheduleAfterAsync<HttpJob>(TimeSpan.FromMinutes(5), new
{
    url = "https://orders.example.com/callback",
    method = "POST",
    body = new { orderId },
    retryStatuses = new[] { 408, 429, 500, 502, 503, 504 },
    retryNetwork = true,
    retryTimeout = true,
    retryBusiness = false,
    reservationRetry = new RetryPolicy(3, 5, 300, 0.15)
}, requestId: requestId, ct: ct);
```

示例最多尝试 3 次，含首次。退避从 5 秒开始，按指数增长并添加随机抖动，最长 300 秒。等候期间释放执行槽。有效的 `Retry-After` 秒数或 HTTP 日期是重试下限，超过本地最大延迟时停止自动重试并写入执行日志。省略 `retryStatuses` 时沿用原行为，状态码不符合条件即允许重试，空数组关闭状态码重试。网络、超时和业务失败开关默认开启，建议对写操作显式配置。接收方必须能按业务唯一键或请求头 `X-EventScheduler-Execution-Id` 去重，超时后对端可能已经提交。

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
| `Mode` | `Auto` | 连接 MySQL 8.0.16+ 的已有库，当前源码自动建表或升级到版本 10。由 DBA 管理结构时先完成迁移，再使用 `Validate` 只校验 |
| `CommandTimeoutSeconds` | 120 | 结构操作命令超时，1～3600 秒 |
| `NodeName` | 机器名与进程 ID | 最长 128 个字符，主备分开命名，不要包含连接信息 |
| `HeartbeatSeconds` | 0 | 0 关闭调度心跳，最大 300 秒。启用后可在资源监控中检查运行状态 |
| `WaitForOwner` | `false` | 同一数据库只允许一个调度所有者。开启后，在启动阶段等候当前所有者释放独占锁 |
| `RecoveryPageSize` | 0 | 源码，设为 1～1024 开启分页恢复，建议从 128 开始。远期预约参数按需读，保留全量轻量索引 |
| `RecoveryBytesLimit` | 0 | 源码，开启分页时限制恢复页 JSON 的累计 UTF-16 字节估算，0 不设限，超限停止恢复。不能代替进程内存限制 |
| `ReconnectAttempts` | 0 | 源码，运行中瞬断最多尝试 1～8 次，默认不自动重连。建议同时启用心跳 |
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
| `Dashboard.Enabled`、`Path`、`Title` | 面板开关、[挂载路径](#自定义管理路径)和页面标题。默认访问 `/job-orbit/`，可配置多级路径 |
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
| `ReservationLimit` / `ReservationReadyLimit` | 0 / 0 | 源码，分别限制休眠预约数和继续唤醒预约时的全局就绪队列长度。0 沿用原策略 |
| `CriticalGroups` / `ReservedPending` | 空 / 0 | 源码，预留给指定组的即时任务，须小于未完成总量上限，远期预约不能占用 |
| `MemoryKeyLimit` / `MemoryEventLimit` | 0 / 1000 | 源码，内存去重键默认不限，可靠事件回执默认限 1000 个事件。超限拒绝新的标识 |
| `RetiredKeyDays` | 0 | 源码，默认永久保留。显式设置 1～36500 天时，清理执行正文后开始计时，在后续执行历史清理批次回收。过期后同一请求可能再次执行 |
| `DispatchesPerSecond` | 0 | 每秒最多派发次数，0 不限，最大 100000 |
| `PauseAfterFailures` | 0 | 连续失败后自动暂停的次数，0 关闭 |
| `DrainTimeoutSeconds` | 0 | 停机宽限时间，0～3600 秒。还需配合宿主关闭超时 |
| `CommandCapacity` | 2048 | 命令队列容量，最大 1000000 |
| `WaitForStartup` | `true` | 普通 Worker 等待调度器就绪，启动校验失败会向调用方报告。设为 `false` 时宿主先启动，调度器在后台恢复。内置管理面板始终后台恢复 |
| `CommandBatchSize` / `DueBatchSize` | 各 64 | 每轮处理的命令数和到期记录数，范围 1～4096 |
| `MisfireThreshold` / `MaxClockWait` | `00:00:30` / `00:01:00` | 错过计划阈值与本地时钟校准最长等待 |
| `ExecutionLogCapacity` | 300 | 当前节点保留的实时日志条数，1～5000。可在线修改 |

### 宿主隔离与重启

**源码配置示例**　以下是 `appsettings.json` 的局部示例，请沿用实际的 MySQL 连接设置。容量仅供试验，部署前需结合任务大小和宿主预算调整。

```json
{
  "JobOrbit": {
    "WaitForStartup": false,
    "PendingLimit": 10000,
    "ReservationLimit": 8000,
    "ReservedPending": 500,
    "CriticalGroups": ["payment"],
    "ReservationReadyLimit": 128,
    "DueBatchSize": 32,
    "DispatchesPerSecond": 50,
    "Storage": {
      "Provider": "MySql",
      "Schema": {
        "MaxRecoveryExecutions": 10000,
        "RecoveryPageSize": 128,
        "RecoveryBytesLimit": 67108864,
        "HeartbeatSeconds": 10,
        "ReconnectAttempts": 3
      }
    }
  }
}
```

使用 `builder.Services.AddHealthChecks().AddCheck<SchedulerHealthCheck>("joborbit", tags: ["ready"]);` 注册调度就绪检查。宿主的存活探针应排除此项，避免因为备机等待或存储重连重启整个应用。可在节点页或 `SchedulerEngine.ReadHealth()` 查看容量和恢复进度。过载请求可根据 `SchedulerValidationException.Code` 和 `RetryAfterSeconds` 决定如何重试，管理 API 对限流和不可用分别返回 HTTP 429、503。

Web 示例使用后台恢复，未完成执行上限为 10,000，示例切到 MySQL 时恢复上限同为 10,000。这是演示配置。生产环境应结合任务参数大小、处理器内存占用和下游并发能力设置上限。记录条数不能代替内存预算。调整在线排队上限时，也要检查下次启动的恢复上限。

调度器恢复完成前，宿主能响应自己的请求。依赖调度的业务应等待其就绪并传递取消令牌，通过 `GetSnapshotAsync` 确认可用。开库失败或运行中出现提交结果不确定时，不要把预约当作成功。记录业务请求 ID，在核实存储状态后复用该 ID 重试。JobOrbit 默认在运行时基础设施故障后停止接单和派发。开启重连后，对受支持的心跳、写入和单条读取瞬断先暂停调度，重新获取所有权并核对原世代和提交凭据。其他节点已经接管、提交结果无法确认或超过重试上限时停止调度。故障会记录到工作日志，不修改整个进程的后台异常策略。后台恢复模式可让其他宿主服务继续运行，显式同步等待启动时仍会向启动方报告失败。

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
    "AutomaticTiering": true,
    "MaintenanceIntervalHours": 1,
    "MaintenanceWindowStart": "01:00:00",
    "MaintenanceWindowEnd": "05:00:00",
    "MaintenanceTimeZone": "Asia/Shanghai",
    "MaintenanceIdleSeconds": 5,
    "MaintenanceBatchSize": 100,
    "MaintenanceMaxBatches": 32,
    "Retention": {
      "Success": 7, "Failure": 30, "DeadLetter": 30, "Other": 7,
      "Logs": 3, "Audit": 180, "Alerts": 30, "SpaceSamples": 60,
      "OperationLogs": 90, "ArchiveCopies": 90,
      "EventReceipts": 0, "WorkflowRuns": 0
    }
  }
}
```

保留天数范围为 0～36500。`HistoryRetentionDays` 为未单独指定的执行类别提供默认值。分类显式设为 0 可停用该类清理。`DeadLetter` 只清理已解决的死信。`Logs` 针对持久化的执行日志，与实时窗口和启动日志相互独立。`ArchiveHistory` 默认关闭，开启后删除前保存执行副本，仍需规划归档空间。自动清理间隔为 1～168 小时，默认 24 小时。

### 空闲归档与日志保留

当前源码对应 MySQL 结构版本 10。管理界面「数据维护 → 保留策略」可逐项改天数，启用自动清理后保存并确认。页面保存的策略优先，恢复默认才重新使用宿主的保留规则。宿主仍控制空闲条件、时段和批次预算。

| 数据表 | 保留项 | 到期处理 |
| --- | --- | --- |
| `es_executions` | `Success`、`Failure`、`DeadLetter`、`Other` | 按完成时间移出终态明细，开归档时同事务写入并校验副本，未解决死信除外 |
| `es_executions` | `Logs` | 仅清除仍在热表的过程日志，保留结果与请求。已转冷的内容跟随归档副本 |
| `es_archive` | `ArchiveCopies` | 从实际归档日起计算，过期同时移除 `es_archive_clock` 记录，旧副本从补登记时起保留完整期限 |
| `es_management` | `Audit`、`Alerts`、`SpaceSamples` | 分别处理普通操作审计、告警及关联确认、空间采样，保留配置版本与渠道状态 |
| `es_operation_logs` | `OperationLogs` | 按写入时间清理自动及手动维护事件，与普通审计独立 |
| `es_event_receipts` | `EventReceipts` | 只清理所有目标均已入队的回执。清理后相同事件 ID 可重新投递 |
| `es_workflows` | `WorkflowRuns` | 仅清理有完成时间的成功实例。保留定义、失败和在途实例。清理后相同请求 ID 可再次启动 |

- `AutomaticTiering` 默认关闭。单独开启时，成功和取消或跳过保留 7 天，失败和已解决死信保留 30 天，执行归档与操作日志分别保留 90 天。显式分类优先于全局天数，全局天数优先于预设。界面的「填入冷热分层方案」只修改草稿并保留已有正数。
- 自动维护和手动热数据归档都要满足空闲条件。可选窗口需成对填写，允许跨午夜。工作队列积压、仍有任务运行、即将调度或未持续空闲时，自动维护约 1 分钟后再检查。每批之间重新判断。长期高频运行时可能一直推迟，应监控表增长并预留低峰容量。
- 每批 1～500 条，默认 500。每轮每个自动分类最多 1～10000 批，默认 64。触及预算后约 1 分钟再检查。MySQL 维护使用独立连接和短事务。日志记录业务条数，关联确认、去重键和索引不重复计数。
- `RetiredKeyDays` 独立控制新退休的去重键，默认永久保留。配置有限期前请确认业务可接受过期后重放。事件回执与成功工作流实例也默认长期保留。业务库 `joborbit_outbox` 的数据归业务方管理，调度库维护不会跨库删除业务数据。

详见[数据维护](docs/任务管理与运维.md#数据维护)和[数据库升级](docs/配置与数据库升级.md)。

## 宿主与节点监控

打开「执行监控 → 资源监控」或从「运行概览」「系统配置」跳转。原节点管理地址 `/job-orbit/#/nodes` 继续有效。全局查看账号可以在同一页检查宿主进程、工作线程、排队情况、分组并发和节点名册。点击执行中、就绪排队、等待重试、延迟预约的数字可查看对应的活动记录。

| 指标 | 读数说明 |
| --- | --- |
| 进程 CPU | 按 .NET 可用逻辑核数归一化，覆盖宿主内的全部工作。首次需要两次采样才能计算使用率 |
| 驻留内存 | 进程实际驻留的物理内存，另列托管内存估算值。悬停可查看累计第 2 代 GC 次数 |
| .NET 线程池 | 线程总数、忙碌工作线程数和排队工作项。与调度引擎的就绪、执行中、重试任务分别统计 |
| 节点状态 | 内存模式显示本地节点。MySQL 模式显示主节点、等待接管的备节点及超时或离线数量 |

并发环按当前生效的并发上限计算。工作线程数 `MaxWorkers` 表示启动时创建的异步调度工作循环数，与宿主的 .NET 线程池分开计量。在线调低上限后，已有执行自然结束，暂时超限时页面会显示超出的数量。

- **专属并发**　`WorkerGroups` 的 `ReservedWorkers` 从生效并发中划出。某组优先使用自己的预留，之后才能占用共享名额，且不能超过该组的 `MaxConcurrency`。分组表按执行快照统计，改组前的执行仍归原组。
- **接单预留**　`ReservedPending` 保护的是未完成任务容量中最后一部分名额，由 `CriticalGroups` 共享。它不会增加工作线程数。延迟预约到期前不占工作线程，但占未完成名额。
- **排队与容量**　就绪排队、等待重试和预约分开显示。条纹表示未设置上限。命令队列是等待引擎处理的内部命令，包含管理请求和完成回执。
- **更新方式**　`GET /job-orbit/api/worker-capacity` 读取基线，任务或参数变化后复用已有 SSE 推送。每批只带发生变化的工作组，无需扫描历史表。分组预留为空的宿主全部使用共享并发。

进程指标只覆盖响应管理请求的宿主。查看其他节点的资源时，请打开该节点的管理面板。多实例代理应将同一管理会话的接口请求和事件流路由至同一节点。

打开上述页面时，面板从 `GET /job-orbit/api/host-resources` 读取最近样本，之后通过已有 SSE 连接每约 5 秒接收一个采样点。最近约两分钟的样本由同一面板的各连接共享，最多保存 25 个点，仅驻留内存。离开这两个页面后停止该连接的资源推送。没有订阅时不会在后台持续采样。采样间断超过 15 秒时重新建立基线，缺失的计数器显示为「—」。

## 工作日志

按要回答的问题选择入口。各类日志的存储和权限不同。

| 要查看的内容 | 在哪里看 | 保留方式 |
| --- | --- | --- |
| 哪一轮归档了哪些表、搬移多少条、何时完成 | 数据维护 → 操作日志，点击批次号 | 独立操作日志表，受 `Retention.OperationLogs` 控制。最近 10 轮摘要另存于控制台 |
| 扫描到哪些程序集、处理器和触发器，服务何时就绪 | 资源监控 → 工作日志 | 当前节点的启动时间线，启用本地归档后可切换最近 10 次启动 |
| 每次尝试的开始、运行、结果和耗时 | 底部状态栏 → 查看全部，或侧栏「实时日志」 | 服务端进程内最近 N 条事件，刷新和重连恢复，重启清空 |
| 处理器写出的业务日志、进度、请求、结果和错误摘要 | 运行中任务或执行历史 → 详情 | 运行中查看实时报告，结束后随执行历史保存，受存储方式与清理策略约束 |

### 启动过程

工作日志为每次启动生成独立 ID，按顺序记录时间、阶段、级别、说明和可测量步骤的耗时。可按启动批次、阶段、关键字筛选。通过已登录面板的 `GET /job-orbit/api/work-log` 查看同样的数据。自定义挂载路径时同步替换路径前缀。需要全局范围和查看权限，并具有管理员或审计权限。

1. **配置与扫描**　检查调度上限、HTTP 来源数量、扫描的程序集、跳过的重复项、排除类型和新增类型数量。
2. **注册与计划**　检查稳定 Key 到处理器类型的映射、执行中间件、自定义规则、特性或配置声明的启动任务。
3. **面板与存储**　检查认证方式、初始化等待、开启存储、实际发生的结构校验与迁移步骤、载入的任务和规则数量。
4. **恢复与就绪**　检查运行策略、历史任务缺少处理器的警告、未完成记录恢复、Worker 启动和最终状态。存储打开失败时按异常类型记录重试，避免打印连接字符串。

调度器接入宿主 `ILogger` 后会补发容器构建前的记录。事件名 `JobOrbitStartup`，事件 ID `1300`。可以在宿主的 `Logging.LogLevel` 中为 `JobOrbit.SchedulerEngine` 设置 `Information`。也可通过依赖注入获取 `JobOrbitWorkLog`，调用 `Current()` 或 `Recent()`。极早发生的配置解析、宿主构建错误仍需检查宿主输出。

内置管理模式默认在账号目录中写入 `joborbit-startup.json`。Worker 或宿主认证模式按需设置 `JobOrbit:WorkLogDirectory`，例如 Linux 的 `/var/lib/joborbit/orders-01` 或 Windows 的 `D:\JobOrbit\orders-01`。每个实例使用独立目录，每次启动至多保留 512 条，超限保留开头和最新步骤并报告省略数。目录不可写时仍可查看当前进程的启动记录。归档只记录启动摘要。

### 实时执行日志

访问 [本地实时日志页](http://127.0.0.1:5080/job-orbit/#/live-log) 或点击底栏「查看全部」。时间按浏览器本地时区显示，短任务在同一批推送内也保留多个阶段。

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
- **下次调度唤醒**　运行概览按浏览器本地时区显示唤醒日期和时间。倒计时通过会话握手校时，最后一分钟圆环随剩余秒数缩短。新计划通过实时推送更新，切页和隐藏标签时暂停计时。调度器唤醒后还需检查并发及派发条件。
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
| 需要独立调试前端 | 在 `src/JobOrbit.Dashboard/ClientApp` 执行 `npm ci` 和 `npm run dev`，固定访问 [本地预览](http://127.0.0.1:5174/)。[开发代理](src/JobOrbit.Dashboard/ClientApp/vite.config.ts) 默认连接本机 `5080`，启动时读取 WebApi 示例的管理路径。可在同目录的 `.env.development.local` 用 `JOBORBIT_API_PORT` 和 `JOBORBIT_API_PATH` 覆盖，修改后重启 Vite |

更多示例和故障处理见[任务管理与运维](docs/任务管理与运维.md)、[接入与运维](docs/接入与运维.md)、[技术方案](docs/技术方案.md)。

## 构建与升级

### 升级到 1.5.0

将直接引用的 JobOrbit 包一并更新到 1.5.0。默认管理路径从 `/scheduler/` 改为 `/job-orbit/`。若要保持原地址不变，升级前将 `JobOrbit:Dashboard:Path` 设为 `/scheduler`。若采用新入口，请同步更新反向代理规则、书签和管理 API 的调用地址。已显式配置的路径仍然生效。

首次安装默认不创建示例任务，已安装的实例可以在「任务管理 → 添加示例任务」补选。运行概览新增调度唤醒倒计时。使用「快速跳转」可以切换页面，发布业务事件请前往「触发器」。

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
