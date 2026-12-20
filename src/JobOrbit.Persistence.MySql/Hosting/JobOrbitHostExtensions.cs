using System.Reflection;
using JobOrbit.Persistence.MySql;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace JobOrbit;

/// <summary>
/// 为通用宿主提供 JobOrbit 的配置和发现入口。Web 集成也走这里，共享存储选择和任务初始化逻辑。
/// </summary>
public static class JobOrbitHostExtensions
{
    /// <summary>从宿主配置读取调度器参数，自动注册业务程序集中的任务、中间件和自定义触发器。</summary>
    /// <param name="builder">已加载 appsettings.json、环境变量及命令行参数的宿主。</param>
    /// <param name="configure">可选的代码覆盖，在配置文件绑定之后执行。</param>
    /// <returns>可继续显式注册其他业务模块的调度器构建器。</returns>
    public static SchedulerBuilder AddJobOrbit(this IHostApplicationBuilder builder, Action<SchedulerOptions>? configure = null)
    {
        var section = GetJobOrbitSection(builder.Configuration);
        var services = builder.Services;
        var scheduler = services.AddJobOrbit(builder.Configuration, configure, section.Key);
        scheduler.WorkLog.Write("配置", $"已绑定 {section.Key} 配置节，运行时 .NET {Environment.Version}");
        try
        {
            Configure(scheduler, builder, section);
            return scheduler;
        }
        catch (Exception ex)
        {
            // 此时还没有宿主 ILogger。已显式指定归档目录时仍能保留扫描失败之前的记录。
            scheduler.WorkLog.Write("注册", $"加载模块或登记启动任务失败（{ex.GetType().Name}）",
                level: Microsoft.Extensions.Logging.LogLevel.Error);
            scheduler.WorkLog.Checkpoint("failed");
            throw;
        }
    }

    // 宿主配置与扫描必须先于 Build 完成，避免为了读日志而提前构造服务容器。
    private static void Configure(SchedulerBuilder scheduler, IHostApplicationBuilder builder, IConfigurationSection section)
    {
        if (section["DataProtectionApplicationName"] is { Length: > 0 } name)
            builder.Services.AddDataProtection().SetApplicationName(name);

        var origins = section.GetSection("Http:AllowedOrigins").Get<string[]>() ?? [];
        if (section.GetValue("Http:Enabled", origins.Length > 0))
        {
            scheduler.AddHttpJob(origins);
            scheduler.WorkLog.Write("配置", $"内置 HTTP 处理器已启用，配置了 {origins.Length} 个允许来源");
        }
        else scheduler.WorkLog.Write("配置", "内置 HTTP 处理器未启用");

        var scan = section.GetSection("Scan");
        if (scan.GetValue("Enabled", true))
        {
            if (scan.GetValue("IncludeApplication", true))
                scheduler.AddJobsFromAssemblies(Assembly.Load(new AssemblyName(builder.Environment.ApplicationName)));
            else scheduler.WorkLog.Write("扫描", "已排除宿主应用程序集");
            foreach (var module in scan.GetSection("Assemblies").Get<string[]>() ?? [])
            {
                // 仅接受程序集简单名称，交由宿主解析已部署的引用，不从配置指定的路径加载 DLL。
                if (string.IsNullOrWhiteSpace(module) || module.IndexOfAny(['/', '\\', ':', ',']) >= 0 ||
                    module.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"{scan.Path}:Assemblies 仅支持程序集简单名称。");
                scheduler.AddJobsFromAssemblies(Assembly.Load(new AssemblyName(module)));
            }
        }

        else scheduler.WorkLog.Write("扫描", "自动扫描已关闭，保留显式注册");
        foreach (var entry in section.GetSection("Jobs").GetChildren())
            StartupJobOptions.Register(scheduler, entry);
    }

    /// <summary>Web 和 Worker 使用同一配置节，避免不同模块分别选中两套存储和权限配置。</summary>
    /// <param name="configuration">宿主的配置根节点。</param>
    /// <returns>当前使用的 JobOrbit 或旧版 Scheduler 配置节。</returns>
    public static IConfigurationSection GetJobOrbitSection(IConfiguration configuration)
    {
        var current = configuration.GetSection("JobOrbit");
        var legacy = configuration.GetSection("Scheduler");
        if (current.Exists() && legacy.Exists())
            throw new InvalidOperationException("请将 JobOrbit 和 Scheduler 的配置合并到同一个配置节，避免存储或权限配置被忽略。");
        return legacy.Exists() ? legacy : current;
    }
}
