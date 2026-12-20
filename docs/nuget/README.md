# JobOrbit · 任务轨道

JobOrbit is an event-driven job scheduler for .NET 10 and .NET 11 with Cron, interval and event triggers, workflows, execution history and an optional ASP.NET Core dashboard.

JobOrbit 可直接运行在 .NET 宿主中，支持内存和 MySQL 存储。管理面板内嵌前端资源，使用方无需部署 Node.js。

| 包 | 用途 |
| --- | --- |
| JobOrbit.AspNetCore | Web 整合包，包含自动发现、配置、存储和控制台 |
| JobOrbit.Core | 调度引擎、内存存储、重试和 HTTP 处理器 |
| JobOrbit.Abstractions | 任务接口、调度契约与数据模型 |
| JobOrbit.Persistence.MySql | MySQL 持久化、配置绑定和数据库迁移 |
| JobOrbit.AdminApi | ASP.NET Core 管理接口 |
| JobOrbit.Dashboard | 含管理接口的可嵌入控制台，支持实时更新、版本回滚和运行统计 |

## 1.6.0 更新

六个包继续支持 .NET 10 和 .NET 11。请将直接引用的 JobOrbit 包统一升级到 1.6.0。

- **任务投递**　支持预约与事件的可靠投递。独立 HTTP 预约默认只尝试一次，可按失败类型配置重试和退避。对有副作用的请求，请先确保接收方能按业务标识去重。
- **运行维护**　资源监控集中展示宿主、工作线程、分组预留、并发和排队情况。支持在空闲时归档执行历史，并按数据类别设置保留期限。
- **用户与审计**　内置用户管理支持分配角色。操作审计可查看登录、退出、修改密码等事件，以及操作 IP、浏览器和设备摘要。
- **MySQL 升级**　表结构升级到第 10 版。第 9 版新增投递回执、去重、归档和操作日志表，第 10 版为 `es_management` 增加可空的 `client_info` 列。升级前请备份数据库和数据保护密钥，先在副本验证迁移，正式切换时停止旧实例写入。自动迁移需要建表和修改表的权限。旧版本无法直接读取新版结构，回退时需恢复对应的备份。

## 1.5.0 更新

从更早版本升级时，请注意以下变化。

- **管理路径变更**　默认入口从 `/scheduler/` 改为 `/job-orbit/`。如需保留旧入口，请在升级前将 `JobOrbit:Dashboard:Path` 设为 `/scheduler`。使用新入口时，请同步更新反向代理、书签和管理 API 调用地址。
- **示例任务**　使用内置登录时，首次手动初始化可按需勾选示例，默认不创建。安装后可在「任务管理 → 添加示例任务」补选，已有任务和回收站中的任务不会被覆盖。
- **管理面板**　运行概览显示下次调度唤醒倒计时。支持快速跳转，列表加载时显示进度提示，长表格滚动时保留表头和分页。发布业务事件的入口移至「触发器」。

## 1.4.0 更新

六个包均提供 `net10.0` 和 `net11.0`。请将直接引用的 JobOrbit 包更新到同一版本。MySQL 沿用第 8 版表结构。原有 `IServiceCollection` 手工注册方式仍可使用。

- 使用 `IScheduler.ScheduleAsync<TJob>` 创建定时任务，使用 `ScheduleAfterAsync<TJob>` 或 `ScheduleAtAsync<TJob>` 预约一次执行。已有任务可以通过 `TriggerAfterAsync` 延迟执行。
- 在「延迟计划」中按时间查看待执行的预约、剩余时间和单次触发器。点开预约详情可以取消该次执行。补跑支持预览计划点。
- 配置 `JobOrbit:Http:AllowedOrigins` 后，具有全局执行权限的管理员可以直接预约 HTTP 请求。请求参数单独加密，执行详情展示脱敏记录。独立预约默认不自动重试，从 1.6.0 起可按需开启。
- 使用 MySQL 时，可通过 `JobOrbit:Storage:Schema:MaxRecoveryExecutions` 限制启动时恢复的未完成执行数量。超过上限时调度器保留记录并停止恢复，核对容量后调整配置再启动。

### 30 分钟后检查订单

在注入了 `IScheduler scheduler` 的业务方法中调用以下代码。`orderId` 是该笔订单的 GUID，`CheckPaymentJob` 是已注册的处理器。业务重投时沿用原请求标识，并在处理器中重新核对订单状态。

```csharp
var executionId = await scheduler.ScheduleAfterAsync<CheckPaymentJob>(
    TimeSpan.FromMinutes(30), new { orderId }, requestId: orderId, ct: ct);
```

保存返回的 `executionId`。订单提前支付时可以调用 `await scheduler.CancelExecutionAsync(executionId, ct)`。若需重启后恢复，请使用持久化存储并保留 Data Protection 密钥环。

### 日志与排障

打开「资源监控 → 工作日志」查看程序集扫描、处理器注册、任务声明、存储初始化和调度恢复。宿主日志的事件 ID 为 1300。内置认证模式默认在账号目录保留最近 10 次启动，也可以配置绝对路径 `JobOrbit:WorkLogDirectory`。

底部状态栏显示最新执行事件，点击「查看全部」进入 `#/live-log`。通过 `JobOrbit:ExecutionLogCapacity` 设置当前节点的内存日志条数，默认 300，范围 1～5000。管理员可在「系统配置 → 引擎参数」在线调整。刷新和断线重连后可恢复，重启清空。处理器的业务日志与结果仍在执行详情中查看。

## Web 项目

安装一个包即可接入。只运行调度器时可以省略 `app.MapJobOrbit()`，此时无需登录服务。

```shell
dotnet add package JobOrbit.AspNetCore --version 1.6.0
```

```csharp
using JobOrbit;

var builder = WebApplication.CreateBuilder(args);
builder.AddJobOrbit();
var app = builder.Build();
app.MapJobOrbit();
app.Run();
```

管理入口默认为 `/job-orbit/`。内置超级管理员无需注册宿主登录服务。首次运行前在 `appsettings.json` 设置 `JobOrbit:Authentication:Username` 和 `Password`，密码为 8 至 256 位。下面的空密码需要在本机填写，也可以通过 `JobOrbit__Authentication__Password` 环境变量提供。请勿将真实密码提交到仓库。

```json
{
  "JobOrbit": {
    "Authentication": { "Username": "admin", "Password": "", "AutoInitialize": false },
    "Dashboard": { "Path": "/job-orbit", "SetupTheme": "Dark" }
  }
}
```

把 `JobOrbit:Dashboard:Path` 改为 `/ops/jobs` 并重启宿主，可使用 `/ops/jobs/` 访问面板。管理 API、登录与实时推送自动使用相同前缀。

登录后可按需勾选示例任务，默认不创建。选择「开始初始化」，可查看存储检查、MySQL 迁移、任务恢复和调度启动的实时记录。`SetupTheme` 可改为 `Light`。进入控制台后，可从顶部调色板切换五套浅色主题和两套深色主题（夜航蓝、松影青）。

内置账号、角色与安装标记保存在服务账号的本地应用数据目录。生产环境建议用 `JobOrbit:Authentication:DataDirectory` 指定独立、持久、可写且不对外提供静态访问的绝对路径。只保存密码哈希，首次创建后可移除初始密码，改密请点击控制台右上角头像，在「修改密码」弹窗中完成。成功初始化的实例重启后自动恢复。无人值守的首次部署可设置 `AutoInitialize=true`。兼容原宿主策略的项目可显式选择 `JobOrbit:Authentication:Mode=Host`。

初始化后，超级管理员可在「系统管理 → 用户管理」创建只读用户、调度操作员、任务维护员、审计员或系统管理员。新账号默认只读，权限覆盖所有任务分组。调岗、停用或重置密码会撤销该用户的全部会话。宿主认证模式和只读面板不开放此入口。

「系统管理 → 操作审计」记录内置登录成功和失败、退出登录、修改密码、启动初始化及管理操作。可查看 IP、浏览器和设备摘要。此功能对应 MySQL 结构版本 10，升级前请备份并在副本上验证。

## Worker 项目

已有 Generic Host 的项目安装 `JobOrbit.Persistence.MySql` 1.6.0 即可。新建控制台项目还需安装与目标框架对应的 `Microsoft.Extensions.Hosting`。默认使用内存，启动时无需 MySQL。

```csharp
using JobOrbit;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.AddJobOrbit();
await builder.Build().RunAsync();
```

## 自动发现与执行计划

将下面的处理器放在宿主项目中。Web 与 Worker 使用同一套发现规则。

```csharp
using JobOrbit;

/// <summary>由调度器自动发现，在执行历史中保存返回值。</summary>
[JobHandler("report")]
public sealed class ReportJob : IScheduledJob<string>
{
    /// <inheritdoc/>
    public ValueTask<string> ExecuteWithResultAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult($"已完成报表 {context.ExecutionId}");
    }
}
```

将以下内容合并到 `appsettings.json` 的同名配置节，初始化完成后每分钟执行一次。也可以省略 `Jobs` 数组，直接在类上使用 `[JobHandler("report", IntervalSeconds = 60)]`。同一任务标识只声明一次。

```json
{
  "JobOrbit": {
    "MaxWorkers": 4,
    "Jobs": [
      { "Key": "minute-report", "HandlerKey": "report", "IntervalSeconds": 60 }
    ]
  }
}
```

- 默认发现应用程序集中的 `IScheduledJob`、`IScheduledJob<T>`、`IJobExecutionMiddleware` 和 `ICustomTriggerRule`。无特性时处理器标识为类名，只有声明了计划或配置了任务才创建任务记录。可在面板中单独创建任务。
- 其他业务类库可用 `JobOrbit:Scan:Assemblies` 指定已引用的程序集简单名称数组。`[JobOrbitIgnore]` 可排除指定类，`JobOrbit:Scan:Enabled=false` 可关闭发现。处理器所依赖的业务服务仍由宿主提供。
- `Jobs` 中的 `HandlerKey` 默认与 `Key` 相同。计划可以使用 `Cron` 和 `TimeZoneId`、`IntervalSeconds` 或完整的 `Trigger`。三者都省略时仅供手工执行。
- 启动时加载配置。持久化存储中已有同名任务时保留原配置、暂停及删除状态。修改已存在的任务请使用面板或 API。
- 新项目使用 `JobOrbit` 配置节。兼容旧的 `Scheduler`，二者不能混用。设置 `JobOrbit__Storage__Provider=MySql` 并通过环境变量 `ConnectionStrings__JobOrbit` 指定已创建的专用数据库，首次初始化时自动建表。生产环境请持久化 Data Protection 密钥环并保持应用标识一致。
- 配置 `JobOrbit:Http:AllowedOrigins` 源地址数组后启用内置 HTTP 处理器。请勿在任务参数中保存明文密钥。

## 1.2.1 更新

修复弹窗中靠近边缘的输入框和日期选择器聚焦时光圈被截断的问题。保留原有表单尺寸、滚动区域和固定操作栏。

## 1.2.0 更新

- 管理员可以在线调整调度参数、查看历史版本并恢复配置。
- 数据维护页展示表行数，支持按分类预览、手动清理和自动保留策略。已确认的清理会在刷新后继续执行，进度通过 SSE 推送。
- 管理面板支持页面链接及浏览器前进、后退。可直接访问 `/job-orbit/#/settings` 和 `/job-orbit/#/maintenance`。

## License

JobOrbit is distributed under the MIT License. The Dashboard package includes third-party notices in `THIRD-PARTY-NOTICES.md`.
