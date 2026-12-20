# JobOrbit.Dashboard · 可独立安装的嵌入式 NuGet

1.3.0 新项目可以只安装 `JobOrbit.AspNetCore`，通过 `builder.AddJobOrbit()` 和 `app.MapJobOrbit()` 使用下文的面板能力。详见[接入说明](../README.md#web-接入)。后文介绍独立安装与手动注册的方式。

## 设计定位

类似 Hangfire Dashboard：宿主应用可选择是否安装和启用，不是独立网站，不是前端 npm 组件交付，不创建新的调度器或数据库连接。

```text
ASP.NET Core 宿主
  ├─ JobOrbit.Core / Persistence.MySql
  │   └─ IScheduler (同一实例)
  └─ 可选 JobOrbit.Dashboard.dll
      ├─ DashboardEndpoints / Authorization / Antiforgery
      ├─ JobOrbit.AdminApi (依赖)
      └─ EmbeddedResource: index.html, assets/*.js, *.css ...
          └─ Vue 3 + TypeScript + HYS-UI
```

依赖方向：Dashboard → AdminApi → Core → Abstractions，MySql 是独立持久化模块。Dashboard 不依赖 MySql，不需要直接读写数据库。使用方只安装需要的包。后台宿主如果是纯 Generic Host，需要显式提供 ASP.NET Core Web 宿主才能暴露 HTTP 管理入口；不要求独立管理站点。

## 接入

使用整合包时，`app.MapJobOrbit()` 默认启用内置管理员、分步初始化和实时记录。可用 `JobOrbit:Dashboard:SetupTheme` 选择 `Dark` 或 `Light`。进入控制台后通过顶栏调色板选择配色，修改会即时应用到侧栏、表格、图表和弹层。详见[内置管理员与首装](配置与数据库升级.md#内置管理员与首装)。

以下手工映射适合需复用宿主认证的项目。

```csharp
using JobOrbit.Dashboard;
// 宿主已注册 IScheduler、浏览器认证方案和 SchedulerAdmin 授权策略
builder.Services.AddJobOrbitDashboard(builder.Configuration);
// app.UseAuthentication(); app.UseAuthorization();
app.MapJobOrbitDashboard();
// 也可显式覆盖：app.MapJobOrbitDashboard("/ops/job-orbit");
```

未调用 Map 或设置 `Enabled=false` 时不注册面板路由。默认入口为 `/job-orbit/`。在 `appsettings.json` 配置 `JobOrbit:Dashboard:Path` 可改变挂载路径。手工注册也兼容旧版 `Scheduler:Dashboard`，可通过 `AddJobOrbitDashboard(config, o => ...)` 覆盖。Path 支持多级路径和 PathBase，不能使用根路径、路由模板或路径穿越。反向代理需正确设置 PathBase。访问无尾斜杠路径时重定向到带斜杠路径。

## 页面与操作

- 调度巡检提供未来 60 分钟的计划负载、同秒冲突、规则风险与错峰试算。访问 `#/inspection` 即可查看。
- 运行概览：任务数、触发器数、待执行、执行中、等待重试、堆项数、下一次唤醒、最近记录。
- 任务：搜索/状态过滤、创建、编辑、暂停、恢复、删除、立即执行、事件发布；HandlerKey 必须来自宿主已注册处理器。
- 触发器：按任务查看、创建、修改、暂停/恢复/删除；一次性、Cron、固定频率、固定延迟、事件、自定义规则、成功依赖。Cron 通过预设或可视化面板选择分、时、日、月和星期，秒规则单独配置。生成结果只读。使用第 0 秒且没有同时限定日期和星期时，面板可预览接下来的 3 次执行。实际调度以宿主 Cronos 为准。
- 历史：按任务、状态、关键字筛选最近 50/100/500 条。状态与搜索在已获取的记录中执行。点击历史或概览的执行记录后，右侧抽屉显示执行时间、异常、尝试和取消请求入口。关闭抽屉后保留原列表位置。
- 工作区通过同源 `GET api/changes` 建立一条 SSE 连接。引擎提交成功后按主键合并并推送变更行、运行报告和指标，页面按版本就地更新。普通变更不再触发浏览器查询，执行结果和 HTTP 请求沿用管理接口的脱敏规则。可手动刷新，显示时间为浏览器本地时区，Cron 使用指定时区。
- 反向代理需允许 `text/event-stream` 流式传输，关闭响应缓冲，空闲超时设为大于 20 秒。服务端空闲时沿用 SSE 心跳推进时间轴、处理统计过期与等待阈值，命中缓存时不读取历史表。重连后重新读取当前页和未结束的详情，不重放旧通知。权限变化会关闭订阅并要求重新加载面板。
- 首次连接的 `ready` 事件返回连接标识。分页请求用 `X-Scheduler-Stream` 关联本标签页，响应通过 `X-Scheduler-Window` 标识当前查询。筛选条件改变后忽略旧窗口的补位。跨页变化只发送有序标识、总数和移入行。连接标识不提供授权，管理端在投递前后复核权限。
- 全量同步限于首次进入、手动刷新、页面激活、重连和局部变更无法覆盖的情形，例如权限范围迁移、批量清理或慢连接积压超限。
- 推送为调度引擎进程内通知。面板需连接持有调度状态的宿主，直接修改数据库不会产生推送。

执行中的任务在概览、任务管理、执行历史和详情抽屉显示动态竖条。任务管理的图标与 `snapshot.runningByJob` 关联，同一任务有多个实例时保留至最后一个实例结束。系统启用减少动态效果时显示静态竖条。

概览从最近 100 条记录中取有起止时间的执行计算耗时。调度延迟取首次开始与计划时间之差，排除未派发和重试记录。两张趋势图可分别切换最近 20、50、100 次，样本不足时展示实际可用记录。成功率为这批记录中成功数占所有已结束执行数的比例，没有已结束的记录时显示“—”。

概览通过 `GET api/executions/overview?timeZoneId=Asia%2FShanghai` 读取最近执行、任务量和分析摘要，携带 `X-Scheduler-Stream` 关联已授权连接。首屏和后续刷新共用引擎内的权限及时区缓存。`X-Overview-Cache` 返回 `hit` 或 `miss`。自定义存储实现 `IExecutionAnalysisStore` 后可展示排行和慢任务。具体口径及缓存生命周期见[运行概览分析](optimizations/2026-12-13-overview-dashboard/analysis.md)。

任务量图按浏览器时区读取可见历史。存储一次聚合得到近 60 分钟、24 小时、30 个自然日的执行创建量，包含当前未结束时间段。重试不会增加执行次数，清理或归档后不计入在线历史。维度切换在本地完成。普通推送只累计快照之后的新建记录，空闲时由 SSE 心跳推进时间轴。自定义存储需实现 `IExecutionVolumeStore` 才能提供此图的数据。

## 前端开发与预览

启动 WebApi 示例后，在 `src/JobOrbit.Dashboard/ClientApp` 下执行 `npm ci` 和 `npm run dev`，访问 `http://127.0.0.1:5174/`。Vite 仅监听本机，将登录、初始化进度、会话和管理请求转发到 `http://127.0.0.1:5080/job-orbit/`，使用示例的内置登录和防伪保护。预览操作会读写示例使用的数据库。Vite 启动时读取 WebApi 示例 `appsettings.json` 中的 `JobOrbit:Dashboard:Path`，管理路径和 Cookie 路径同步调整。若后端使用其他端口或路径，可在 `.env.development.local` 设置 `JOBORBIT_API_PORT` 和 `JOBORBIT_API_PATH` 后重启 Vite，前端端口仍为 `5174`。

- `src/features` 按 overview、jobs、triggers、history 聚合页面、编辑器和领域规则。
- `src/shared/components` 集中封装 HYS-UI 控件和跨页面组件。页面通过这些组件使用表格、选择器、输入框、日期时间和对话框。
- `src/layout` 负责导航和页面滚动，`src/styles` 管理主题变量、布局和控件样式。
- `Workspace.vue` 使用 `Transition` 与 `KeepAlive` 缓存四个页面。侧栏切换保留各页筛选、分页、选中项和滚动位置，重新激活时更新数据。弹窗、抽屉和页面过渡遵循系统的减少动态效果设置。整页重载会清空内存中的界面状态。
- 提交前运行 `npm run format:check` 和 `npm run build`。后者包含 Vue TypeScript 严格检查和 Vite 打包。

## 路由与安全

内置模式只公开登录外壳、静态资源、匿名防伪握手及登录入口。初始化控制、进度推送、改密和退出需要独立会话。管理 API 同时验证登录和就绪状态。手工调用 `MapJobOrbitDashboard()` 时，资源和接口沿用宿主的 `SchedulerAdmin` 策略，需要宿主注册认证方案与策略。

所有写操作校验 ASP.NET Core IAntiforgery token；session 生成 cookie 与 request token，Vue 使用内存保存 token、同源 credentials 和宿主配置的 header。只读模式在服务端拒绝业务写操作，不仅隐藏按钮。宿主不要禁用 antiforgery Header，生产用 HTTPS、持久化 Data Protection keys、严格授权、限流和审计。不允许跨域通配的凭据策略。静态资源及 API 响应设 no-store、nosniff、DENY framing；不使用外部 CDN。业务 Payload、错误详情可能含敏感数据，面板只允许可信管理员访问；不提供字段级脱敏/租户级隔离。若宿主另行映射 AdminApi，必须单独限制为非浏览器凭证或实现防伪；Dashboard 的 ReadOnly 不会管控其他端点。

API 使用 ASP.NET Core Web 默认 camelCase JSON；前端兼容整数及字符串枚举（写入整数），自定义全局 JSON 序列化策略须维持此契约。宿主认证失败、只读和验证失败均由服务器处理。

## 构建/打包

维护者使用 Node 22.12+。单独开发 net10.0 可用 .NET 10 SDK，双目标构建和打包需要 .NET 11 SDK。`ClientApp` 通过 npm install（首次）/npm ci（有 lock）+ vue-tsc + vite build 产出相对路径资源。MSBuild 在 AssignTargetPaths 前将 dist/index.html 和 dist/assets/* 以资源名 `JobOrbit.Dashboard.Asset.<filename>` 嵌入 DLL；`dotnet pack` 只需发布程序集和依赖元数据。资源缺失时构建/映射直接失败，禁止静默打包空面板。`SkipDashboardClientBuild=true` 仅在维护者已生成 dist 时用于复用构建产物。消费者安装 NuGet 后不运行上述 Target，不需要 Node 或 npm，也无需复制 wwwroot 文件。运行时不访问网络下载前端。

前端通过 `package-lock.json` 锁定依赖。发布时请检查 HYS-UI、Lucide 等第三方依赖的许可声明。
