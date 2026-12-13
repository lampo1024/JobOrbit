# EventScheduler 1.1.0 · .NET 10 事件驱动调度组件

基于 `PriorityQueue`、`Channel`、`TimeProvider`、`BackgroundService` 的单写者调度引擎。运行期间不周期性扫描任务表。支持 Memory、MySQL 持久化、自动迁移与可选的嵌入式 Dashboard。

**交付状态：源码版。** 本环境没有 .NET SDK，npm registry DNS 不可用；未运行 .NET 编译、测试、真实 MySQL、Vue 类型检查或打包。没有预编译 DLL/NuGet 或 dist，不要将源码包当作已验证的生产二进制。

## 1. 使用方：安装 NuGet 后即可集成

以下包由本源码构建脚本生成，尚未发布到公共 NuGet。先执行第 4 节构建，再添加本地包源（也可以使用公司内部源）：

```powershell
dotnet nuget add source D:\EventScheduler\artifacts --name EventSchedulerLocal
dotnet add package EventScheduler.Persistence.MySql --version 1.1.0
dotnet add package EventScheduler.Dashboard --version 1.1.0
```

只需要调度器而不需要 Dashboard 时，不安装 `EventScheduler.Dashboard`。纯内存/代码配置可只安装 `EventScheduler.Core`。配置文件式注册（含 Memory/Auto/MySql 选项）目前由 MySql 包提供。

### appsettings.json

```json
{
  "ConnectionStrings": {
    "Scheduler": "Server=localhost;Database=event_scheduler;User ID=scheduler;Password=REPLACE;"
  },
  "Scheduler": {
    "Storage": { "Provider": "MySql" },
    "Dashboard": { "Enabled": true, "Path": "/scheduler", "AuthorizationPolicy": "SchedulerAdmin" }
  }
}
```

首次启动自动创建组件表并执行增量迁移（目标数据库本身须已创建）。无需先跑 SQL；生产环境请用环境变量/密钥管理提供密码。全部配置及默认值见 `docs/配置与数据库升级.md`。

### Program.cs（已有宿主身份认证）

```csharp
using EventScheduler;
using EventScheduler.Persistence.MySql;
using EventScheduler.Dashboard;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEventScheduler(builder.Configuration)
    .AddJob<MemberStatisticsJob>("member.statistics");
// 宿主先注册自己的身份认证方案（Cookie/OIDC 等）。
builder.Services.AddAuthorization(o => o.AddPolicy("SchedulerAdmin", p => p.RequireRole("SchedulerAdmin")));
builder.Services.AddEventSchedulerDashboard(builder.Configuration);
var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapEventSchedulerDashboard();
app.Run();
```

`MemberStatisticsJob` 实现 `IScheduledJob`，由宿主提供。上述代码假设已有可进行浏览器登录的认证方案；完整可运行的本地 Basic 认证示例见 `samples/EventScheduler.Sample.WebApi`。

访问宿主 `/scheduler/`。Dashboard 的 Vue + TypeScript + HYS-UI 静态资源嵌入其 DLL，由同一个 ASP.NET Core 应用提供。不需要单独的管理站点、Node.js 运行时、npm 安装或额外数据库连接。仅包的维护者编译源码时需要 Node.js。

## 2. 任务注册

在 Dashboard 新建任务时，可在「触发器」页签配置首个触发器，与任务一次保存。任务详情支持复制、编辑关联规则及查看最近执行。临时执行、日期补跑、重放、告警与清理的操作步骤和配置见[任务管理与运维](docs/任务管理与运维.md)。

也可使用 `IScheduler` 注册任务和首个触发器。

```csharp
await scheduler.RegisterAsync(
    new JobDefinition("daily-member-stats", "member.statistics", TimeoutSeconds: 1800),
    TriggerDefinition.Daily("0 0 2 * * *", "Asia/Shanghai"));
```

JobKey 唯一且不可变；重复注册前检查已有定义。处理器必须在 DI 中显式注册。修改任务请走 IScheduler，禁止直接写数据库。任务执行为至少一次，业务副作用需要幂等。

### 记录执行结果

有返回值的任务可实现 `IScheduledJob<TResult>`，由调度器保存 `ExecuteWithResultAsync` 的返回值。原有 `IScheduledJob` 可以在处理器中调用 `context.Journal.SetResult(text)` 或 `context.Journal.SetJsonResult(value)`。在「执行历史 → 详情」中查看并复制本次尝试的结果和日志。参见[示例及记录上限](docs/任务管理与运维.md)。

### 内置 HTTP 任务

示例已注册 `http` 处理器。在「任务管理 → 新建任务」选择「HTTP 请求 · http」，默认的 `GET http://127.0.0.1:5080/` 可直接验证。保存后可手动执行，也可以在任务行点击「触发器」添加定时计划。

其他宿主在现有 `AddEventScheduler(...)` 调用后追加 `.AddHttpJob("https://api.example.org")`，可传入多个源地址。示例通过 `Scheduler:Http:AllowedOrigins` 数组配置，修改后重启宿主生效。每项包含协议、主机和可选端口，该来源下的所有路径均可访问。处理器不会自动跟随重定向。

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

## 3. 本地示例

源码构建需 .NET 10 SDK、Node.js >=22.12、可访问 NuGet/npm。Windows PowerShell：

```powershell
$env:SchedulerAdmin__ApiKey = 'replace-with-a-long-local-secret'
dotnet run --project samples/EventScheduler.Sample.WebApi
```

浏览器打开 `http://127.0.0.1:5080/scheduler/`，Basic 用户名 `admin`，密码为上述环境变量。示例默认使用 Memory，不配置密钥则拒绝访问；Basic 仅用于本地演示，生产使用宿主现有认证与 HTTPS。

测试 MySQL：

```powershell
docker compose up -d --wait
$env:Scheduler__Storage__Provider = 'MySql'
$env:ConnectionStrings__Scheduler = 'Server=127.0.0.1;Port=3307;Database=event_scheduler;User ID=scheduler;Password=local-scheduler-only;SslMode=Preferred;'
dotnet run --project samples/EventScheduler.Sample.WebApi
```

Docker 只创建空库，组件负责表结构。另一 Worker 示例 `dotnet run --project samples/EventScheduler.Sample.Worker`，同一 MySQL 数据库不能同时启动两个调度所有者。`scheduler.http` 可在显式启用 `SchedulerAdmin__EnableStandaloneApi=true` 后使用独立 Header API（仅非浏览器客户端）。

## 4. 源码构建及 NuGet 打包（包维护者）

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build.ps1
```

Linux/macOS：`bash scripts/build.sh`。脚本构建 Solution、运行测试、输出 `artifacts/*.nupkg`。Dashboard 的 MSBuild Target 自动执行 npm install（首次）或 npm ci（已有锁文件）、vue-tsc、Vite，然后将 dist 资源嵌入 DLL。不要在未生成前端产物时跳过此步骤。首次在线构建生成 package-lock.json，维护者应提交锁文件，此后使用 npm ci。

设置 `ES_TEST_MYSQL` 为专用测试库连接字符串可附加真实 MySQL 测试。CI 配置含 Node、SDK、MySQL。不要在生产数据库运行测试。

## 5. 模块

| 模块 | 说明 |
|---|---|
| EventScheduler.Abstractions | 公共模型和接口 |
| EventScheduler.Core | 调度引擎、Memory、触发器、Worker、指标 |
| EventScheduler.Persistence.MySql | 配置注册、MySQL 持久化与迁移 |
| EventScheduler.AdminApi | 可选管理 API，不含前端 |
| EventScheduler.Dashboard | 可选 NuGet：嵌入 Vue/HYS-UI、统一认证、防伪、只读模式 |
| samples | Web 宿主和 Worker 示例 |
| tests | 调度、配置、Dashboard、MySQL 测试 |

查看[迭代部署与验收](docs/迭代部署与验收.md)，了解当前管理 API 变更、授权、通知、分类清理、工作流和主备配置。查看[迭代方案与实施清单](docs/迭代方案与实施清单.md)，按版本和模块查阅功能状态、剩余工作及验收要点。

详细文档：`docs/技术方案.md`（核心设计）、`docs/配置与数据库升级.md`、`docs/Dashboard集成方案.md`、`docs/接入与运维.md`、`docs/测试与验收.md`、`docs/交付检查记录.md`。
