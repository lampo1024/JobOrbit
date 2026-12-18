namespace JobOrbit;

/// <summary>
/// 宿主通过依赖注入提供给内置首装页的可选任务。只有管理员选中后，调度引擎才会将它与启动任务一起校验、提交。
/// </summary>
/// <param name="Definition">使用已注册处理器的任务定义，Key 同时作为选项标识。</param>
/// <param name="Description">供管理员判断是否启用的执行方式与影响说明。</param>
/// <param name="Trigger">首条触发规则，留空时仅供手动执行。</param>
public sealed record InitializationSample(JobDefinition Definition, string Description, TriggerDefinition? Trigger = null);

/// <summary>初始化事件只包含固定阶段说明，供内置管理入口实时推送并在断线后重放。</summary>
internal sealed record InitializationStep(int Id, string State, int Percent, string Message, DateTimeOffset AtUtc,
    int? SchemaVersion, int? TargetVersion);

/// <summary>管理端与 SchedulerEngine 共享的单次启动状态。只有启用内置登录的 Web 宿主才创建此协调器。</summary>
internal sealed class SchedulerInitialization
{
    private readonly object _gate = new();
    private readonly List<InitializationStep> _steps = [];
    private TaskCompletionSource _start = Signal();
    private TaskCompletionSource _changed = Signal();
    private readonly Action _markInstalled;
    // 只有存储初始化阶段复用迁移事件。工作日志独立保留重试历史，首装进度在重试时重新计数。
    internal JobOrbitWorkLog? StorageLog { get; set; }

    /// <summary>在宿主监听前决定是否等待首位管理员，已安装的节点不依赖浏览器启动。</summary>
    /// <param name="auto">自动进入启动流程。</param><param name="markInstalled">所有迁移和恢复成功后记录已安装。</param>
    internal SchedulerInitialization(bool auto, Action markInstalled)
    {
        _markInstalled = markInstalled;
        Add("pending", 0, "等待管理员开始初始化");
        if (auto) Start();
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>读取最近状态，供路由在加载调度数据前判断是否就绪。</summary>
    internal InitializationStep Latest { get { lock (_gate) return _steps[^1]; } }

    /// <summary>首次接受的选择在启动信号发出前冻结，存储重试沿用原选择。</summary>
    internal IReadOnlyList<InitializationSample> Samples { get; private set; } = [];

    /// <summary>多个窗口同时提交时，只有第一份选择生效。相同请求可以安全重发。</summary>
    /// <param name="samples">来自服务端目录的示例。省略表示首次不创建，重试沿用首次选择。</param>
    /// <returns>已经接受请求或同一请求已启动，选择冲突则返回 false。</returns>
    internal bool Start(InitializationSample[]? samples = null)
    {
        lock (_gate)
        {
            if (Latest.State == "pending") Samples = samples ?? [];
            else if (samples != null && !Samples.SequenceEqual(samples)) return false;
            if (Latest.State is not ("pending" or "retry")) return true;
            if (Latest.State == "retry") _steps.Clear();
            Add("running", 3, "开始检查调度存储");
            _start.TrySetResult();
            return true;
        }
    }

    /// <summary>等待人工启动或重试，浏览器断开不影响迁移。</summary>
    /// <param name="ct">仅宿主停止可取消等待。</param><returns>开始本次尝试的信号。</returns>
    internal Task WaitAsync(CancellationToken ct)
    {
        lock (_gate) return _start.Task.WaitAsync(ct);
    }

    /// <summary>存储尚未交给调度器时可重新打开。打开后的恢复失败不能在同一个引擎上重试。</summary>
    internal void Retry()
    {
        lock (_gate)
        {
            _start = Signal();
            Add("retry", Latest.Percent, "存储初始化失败，请检查连接、建表权限、版本或调度锁，修复后重试。");
        }
    }

    /// <summary>原子读取进度历史和下一次通知，避免订阅时遗漏最后一步。</summary>
    /// <returns>当前启动尝试的只读快照和等待新事件的信号。</returns>
    internal (InitializationStep[] Steps, Task Changed) Read()
    {
        lock (_gate) return ([.. _steps], _changed.Task);
    }

    /// <summary>完成一个真实启动步骤后记录进度。</summary>
    /// <param name="percent">按阶段分配的完成比例。</param><param name="message">不含异常原文或连接信息的中文描述。</param>
    internal void Report(int percent, string message) => Add("running", percent, message);

    /// <summary>只在校验或提交结构版本后报告进度，页面可显示真实版本，不依赖解析日志文案。</summary>
    /// <param name="version">已完成的结构版本。</param><param name="target">本次升级目标版本。</param>
    /// <param name="message">该版本的中文说明。</param>
    internal void ReportSchema(int version, int target, string message) =>
        Add("running", 20 + 44 * version / target, message, version, target);

    /// <summary>记录初始化成功，依赖该标记的下一次部署可自动运行。</summary>
    internal void Installed() => _markInstalled();

    /// <summary>工作线程已启动，允许进入控制台。</summary>
    internal void Ready() => Add("ready", 100, "调度器已就绪");

    /// <summary>已载入的引擎不能安全地重复恢复，应由管理员处理错误后重启。</summary>
    internal void Failed() => Add("failed", Latest.Percent, "调度恢复失败，请检查宿主日志、任务配置和账号目录权限，修复后重启。");

    private void Add(string state, int percent, string message, int? version = null, int? target = null)
    {
        if (state == "running" && percent is > 3 and < 76)
            StorageLog?.Write(version.HasValue ? "迁移" : "存储", message);
        lock (_gate)
        {
            _steps.Add(new(_steps.Count + 1, state, percent, message, DateTimeOffset.UtcNow, version, target));
            _changed.TrySetResult();
            _changed = Signal();
        }
    }
}

/// <summary>支持报告内部初始化阶段的存储扩展。自定义存储仍可只实现 ISchedulerStore。</summary>
internal interface IInitializingStore
{
    /// <summary>独占打开存储并报告迁移进度。</summary>
    /// <param name="progress">当前 Web 宿主的启动状态。</param><param name="ct">宿主取消令牌。</param>
    /// <returns>供调度器恢复的快照。</returns>
    Task<StoreSnapshot> OpenAsync(SchedulerInitialization progress, CancellationToken ct);
}
