using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JobOrbit;

/// <summary>在构建服务容器前为 SchedulerBuilder 发现扩展类型，执行时仍由原有工作线程按作用域解析。</summary>
public sealed partial class SchedulerBuilder
{
    private readonly HashSet<Assembly> _scanned = [];

    /// <summary>扫描给定程序集中的任务、执行中间件与自定义触发器，不实例化业务类型。</summary>
    /// <param name="assemblies">宿主或业务模块程序集，重复传入只扫描一次。</param>
    /// <returns>当前构建器，供继续注册其他模块。</returns>
    public SchedulerBuilder AddJobsFromAssemblies(params Assembly[] assemblies)
    {
        foreach (var assembly in assemblies)
        {
            var name = assembly.GetName().Name;
            if (assembly.IsDynamic || !_scanned.Add(assembly))
            {
                WorkLog.Write("扫描", $"跳过{(assembly.IsDynamic ? "动态" : "重复")}程序集 {name}");
                continue;
            }
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            WorkLog.Write("扫描", $"开始扫描程序集 {name}");
            var handlers = 0;
            var middleware = 0;
            var rules = 0;
            var excluded = 0;
            // 固定同一程序集的中间件顺序，避免运行环境改变管道执行次序。
            var types = assembly.GetTypes();
            foreach (var type in types.OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters) continue;
                if (type.IsDefined(typeof(JobOrbitIgnoreAttribute), false)) { excluded++; continue; }
                if (typeof(IScheduledJob).IsAssignableFrom(type))
                {
                    var attr = type.GetCustomAttribute<JobHandlerAttribute>();
                    var key = attr?.Key ?? type.Name;
                    if (_registry.Contains(key) && _registry.GetHandler(key) != type)
                        throw new InvalidOperationException($"处理器标识 {key} 同时用于 {_registry.GetHandler(key).FullName} 和 {type.FullName}，请通过 [JobHandler] 区分。");
                    if (!_registry.Contains(key))
                    {
                        _registry.Add(key, type);
                        handlers++;
                    }
                    Services.TryAddScoped(type);
                    if (attr is not null && (attr.Cron != null || attr.IntervalSeconds != 0))
                    {
                        if (attr.Cron != null && attr.IntervalSeconds != 0)
                            throw new InvalidOperationException($"任务 {key} 不能同时指定 Cron 和 IntervalSeconds。");
                        DeclareStartupJob(new(key, key), attr.Cron != null
                            ? TriggerDefinition.Daily(attr.Cron, attr.TimeZoneId)
                            : TriggerDefinition.Rate(attr.IntervalSeconds), "特性");
                    }
                }
                if (typeof(IJobExecutionMiddleware).IsAssignableFrom(type))
                {
                    var before = Services.Count;
                    Services.TryAddEnumerable(ServiceDescriptor.Scoped(typeof(IJobExecutionMiddleware), type));
                    if (Services.Count > before)
                    {
                        middleware++;
                        WorkLog.Write("注册", $"执行中间件 {type.FullName}");
                    }
                }
                if (typeof(ICustomTriggerRule).IsAssignableFrom(type))
                {
                    var before = Services.Count;
                    Services.TryAddEnumerable(ServiceDescriptor.Singleton(typeof(ICustomTriggerRule), type));
                    if (Services.Count > before)
                    {
                        rules++;
                        WorkLog.Write("注册", $"自定义触发规则 {type.FullName}");
                    }
                }
            }
            WorkLog.Write("扫描", $"{name} 扫描完成，共 {types.Length} 个类型，显式排除 {excluded} 个，新增处理器 {handlers} 个、中间件 {middleware} 个、触发规则 {rules} 个", start);
        }
        return this;
    }

    /// <summary>声明仅在存储中不存在相同标识时创建的初始任务，保留管理面板的编辑和删除状态。</summary>
    /// <param name="definition">任务及已注册处理器的标识。</param>
    /// <param name="trigger">首个触发规则，省略时只允许手动执行。</param>
    /// <returns>当前构建器。</returns>
    public SchedulerBuilder AddStartupJob(JobDefinition definition, TriggerDefinition? trigger = null)
        => DeclareStartupJob(definition, trigger, "代码");

    /// <summary>统一登记启动声明，校验通过不表示已写入存储，实际结果由引擎在提交后记录。</summary>
    /// <param name="definition">任务定义。</param><param name="trigger">可选初始规则。</param>
    /// <param name="source">声明来源。</param><returns>当前构建器。</returns>
    internal SchedulerBuilder DeclareStartupJob(JobDefinition definition, TriggerDefinition? trigger, string source)
    {
        TriggerCalculator.ValidateKey(definition.Key, "JobKey");
        if (!_registry.StartupJobs.TryAdd(definition.Key, (definition, trigger)))
            throw new InvalidOperationException($"启动任务 {definition.Key} 重复，请只在特性、配置或代码中的一处声明。");
        WorkLog.Write("计划", $"已声明 {definition.Key}（{source}，{trigger?.Kind.ToString() ?? "手动执行"}）");
        return this;
    }
}
