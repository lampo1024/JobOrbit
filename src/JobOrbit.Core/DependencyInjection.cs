using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace JobOrbit;

/// <summary>SchedulerBuilder 收集的处理器和启动任务，由调度引擎统一校验与解析。</summary>
public sealed class JobRegistry
{
    internal JobOrbitWorkLog WorkLog { get; } = new();
    internal Dictionary<string, (JobDefinition Definition, TriggerDefinition? Trigger)> StartupJobs { get; } = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Type Handler, Action<string?>? Validate, bool Selectable)> _handlers = new(StringComparer.Ordinal);
    // 类型调用不能任意选取同一实现绑定的多个处理器标识，避免投递给错误的业务配置。
    private readonly Dictionary<Type, string?> _keysByType = new();

    /// <summary>将处理器与对应的参数校验一起注册，保存任务时无需实例化执行器。</summary>
    /// <param name="key">任务定义引用的唯一处理器标识。</param>
    /// <param name="handler">由工作线程从依赖注入容器解析的处理器类型。</param>
    /// <param name="validate">保存前的同步参数校验，不能发送网络请求。</param>
    /// <param name="selectable">仅服务固定任务的内部处理器不能成为用户新建任务时的默认选项。</param>
    internal void Add(string key, Type handler, Action<string?>? validate = null, bool selectable = true)
    {
        TriggerCalculator.ValidateKey(key, "HandlerKey");
        if (!_handlers.TryAdd(key, (handler, validate, selectable))) throw new InvalidOperationException($"Handler '{key}' already registered.");
        if (!_keysByType.TryAdd(handler, key)) _keysByType[handler] = null;
        WorkLog.Write("注册", $"任务处理器 {key} → {handler.FullName}");
    }
    public IReadOnlyList<string> Keys => _handlers.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    /// <summary>仅向管理面板提供可绑定到任意新任务的处理器。</summary>
    internal string[] SelectableKeys => _handlers.Where(x => x.Value.Selectable).Select(x => x.Key).Order(StringComparer.Ordinal).ToArray();
    public bool Contains(string key) => _handlers.ContainsKey(key);
    /// <summary>解析代码中引用的处理器，只允许已通过扫描或显式注册的类型。</summary>
    /// <param name="type">业务方指定的任务类型。</param><returns>注册表中与该类型唯一对应的标识。</returns>
    internal string HandlerKey(Type type)
    {
        if (!_keysByType.TryGetValue(type, out var key))
            throw new SchedulerValidationException($"处理器 {type.Name} 未注册，请检查自动扫描或 AddJob 注册。");
        return key ?? throw new SchedulerValidationException($"处理器 {type.Name} 对应多个标识，请使用明确的处理器标识注册任务。");
    }
    public Type GetHandler(string key) => _handlers.TryGetValue(key, out var entry) ? entry.Handler
        : throw new InvalidOperationException($"Handler '{key}' is not registered in this deployment.");

    /// <summary>对已注册处理器的任务参数执行专用校验。</summary>
    /// <param name="key">已验证存在的处理器标识。</param>
    /// <param name="payload">任务定义中将要持久化的参数。</param>
    internal void ValidatePayload(string key, string? payload) => _handlers[key].Validate?.Invoke(payload);
}

public sealed partial class SchedulerBuilder
{
    public IServiceCollection Services { get; }
    private readonly JobRegistry _registry;
    internal JobOrbitWorkLog WorkLog => _registry.WorkLog;
    internal SchedulerBuilder(IServiceCollection services, JobRegistry registry) => (Services, _registry) = (services, registry);
    public SchedulerBuilder AddJob<T>(string handlerKey) where T : class, IScheduledJob
    {
        _registry.Add(handlerKey, typeof(T));
        Services.TryAddScoped<T>();
        return this;
    }

    /// <summary>启用内置 http 处理器，由宿主明确指定任务可以请求的服务。</summary>
    /// <param name="allowedOrigins">允许的 HTTP 或 HTTPS 源地址，包含协议、主机和可选端口。</param>
    /// <returns>当前调度器构建器，可继续注册其他处理器。</returns>
    public SchedulerBuilder AddHttpJob(params string[] allowedOrigins)
    {
        var options = new HttpJobOptions(allowedOrigins);
        _registry.Add("http", typeof(HttpJob), options.ValidatePayload);
        Services.AddSingleton(options);
        // 使用宿主的密钥环，原始 HTTP 参数仅在调度执行和重放时恢复。
        Services.AddDataProtection();
        Services.AddSingleton<HttpJob>();
        return this;
    }
    public SchedulerBuilder AddMiddleware<T>() where T : class, IJobExecutionMiddleware
    {
        Services.AddScoped<IJobExecutionMiddleware, T>();
        WorkLog.Write("注册", $"执行中间件 {typeof(T).FullName}（手动）");
        return this;
    }
    public SchedulerBuilder AddCustomTrigger<T>() where T : class, ICustomTriggerRule
    {
        Services.AddSingleton<ICustomTriggerRule, T>();
        WorkLog.Write("注册", $"自定义触发规则 {typeof(T).FullName}（手动）");
        return this;
    }
    public SchedulerBuilder UseStore<T>() where T : class, ISchedulerStore
    {
        Services.RemoveAll<ISchedulerStore>();
        Services.AddSingleton<ISchedulerStore, T>();
        return this;
    }
    public SchedulerBuilder UseStore(Func<IServiceProvider, ISchedulerStore> factory)
    {
        Services.RemoveAll<ISchedulerStore>();
        Services.AddSingleton<ISchedulerStore>(factory);
        return this;
    }
    public SchedulerBuilder UseTimerQueue<T>() where T : class, ISchedulerTimerQueue
    {
        Services.RemoveAll<ISchedulerTimerQueue>();
        Services.AddSingleton<ISchedulerTimerQueue, T>();
        return this;
    }
    public SchedulerBuilder UseClock(TimeProvider provider)
    {
        Services.RemoveAll<TimeProvider>();
        Services.AddSingleton(provider);
        return this;
    }
}

public static class SchedulerServiceCollectionExtensions
{
    public static SchedulerBuilder AddJobOrbit(this IServiceCollection services, Action<SchedulerOptions>? configure = null)
    {
        if (services.Any(x => x.ServiceType == typeof(SchedulerEngine)))
            throw new InvalidOperationException("Only one JobOrbit per service provider.");
        var options = new SchedulerOptions(); configure?.Invoke(options); options.Validate();
        var registry = new JobRegistry();
        registry.WorkLog.DirectoryPath = options.WorkLogDirectory;
        registry.WorkLog.Write("配置", $"调度参数已校验，Worker 上限 {options.MaxWorkers}，命令容量 {options.CommandCapacity}，工作组 {options.WorkerGroups.Count} 个");
        services.AddSingleton(registry.WorkLog);
        services.AddSingleton(options);
        services.AddSingleton(registry);
        services.AddDataProtection();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISchedulerStore, MemorySchedulerStore>();
        services.TryAddSingleton<ISchedulerTimerQueue, MinHeapTimerQueue>();
        services.AddSingleton<SchedulerAlerts>();
        services.AddSingleton<SchedulerEngine>();
        services.AddSingleton<IScheduler>(sp => sp.GetRequiredService<SchedulerEngine>());
        services.AddHostedService<SchedulerEngine>(sp => sp.GetRequiredService<SchedulerEngine>());
        services.AddHostedService<SchedulerAlerts>(sp => sp.GetRequiredService<SchedulerAlerts>());
        services.AddHostedService<HistoryRetentionService>();
        return new(services, registry);
    }
}
