using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace EventScheduler;

public sealed class JobRegistry
{
    private readonly Dictionary<string, (Type Handler, Action<string?>? Validate)> _handlers = new(StringComparer.Ordinal);

    /// <summary>将处理器与对应的参数校验一起注册，保存任务时无需实例化执行器。</summary>
    /// <param name="key">任务定义引用的唯一处理器标识。</param>
    /// <param name="handler">由工作线程从依赖注入容器解析的处理器类型。</param>
    /// <param name="validate">保存前的同步参数校验，不能发送网络请求。</param>
    internal void Add(string key, Type handler, Action<string?>? validate = null)
    {
        TriggerCalculator.ValidateKey(key, "HandlerKey");
        if (!_handlers.TryAdd(key, (handler, validate))) throw new InvalidOperationException($"Handler '{key}' already registered.");
    }
    public IReadOnlyList<string> Keys => _handlers.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    public bool Contains(string key) => _handlers.ContainsKey(key);
    public Type GetHandler(string key) => _handlers.TryGetValue(key, out var entry) ? entry.Handler
        : throw new InvalidOperationException($"Handler '{key}' is not registered in this deployment.");

    /// <summary>对已注册处理器的任务参数执行专用校验。</summary>
    /// <param name="key">已验证存在的处理器标识。</param>
    /// <param name="payload">任务定义中将要持久化的参数。</param>
    internal void ValidatePayload(string key, string? payload) => _handlers[key].Validate?.Invoke(payload);
}

public sealed class SchedulerBuilder
{
    public IServiceCollection Services { get; }
    private readonly JobRegistry _registry;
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
        return this;
    }
    public SchedulerBuilder AddCustomTrigger<T>() where T : class, ICustomTriggerRule
    {
        Services.AddSingleton<ICustomTriggerRule, T>();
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
    public static SchedulerBuilder AddEventScheduler(this IServiceCollection services, Action<SchedulerOptions>? configure = null)
    {
        if (services.Any(x => x.ServiceType == typeof(SchedulerEngine)))
            throw new InvalidOperationException("Only one EventScheduler per service provider.");
        var options = new SchedulerOptions(); configure?.Invoke(options); options.Validate();
        var registry = new JobRegistry();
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
        if (options.HistoryRetentionDays > 0 || options.Retention.Values.Any(days => days > 0)) services.AddHostedService<HistoryRetentionService>();
        return new(services, registry);
    }
}
