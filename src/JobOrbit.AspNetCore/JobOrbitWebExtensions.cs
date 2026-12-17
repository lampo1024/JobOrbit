using System.Text.Json;
using System.Text.Json.Serialization;
using JobOrbit.Dashboard;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace JobOrbit;

/// <summary>
/// ASP.NET Core 接入入口。复用通用宿主的发现与配置逻辑，面板仅在调用 MapJobOrbit 后对外提供路由。
/// </summary>
public static class JobOrbitWebExtensions
{
    /// <summary>注册调度器、嵌入式面板与管理接口，默认使用独立管理员账号。</summary>
    /// <param name="builder">现有 Web 宿主。</param>
    /// <param name="configure">覆盖配置文件中的调度参数。</param>
    /// <returns>可用于添加其他业务程序集或自定义调度组件的构建器。</returns>
    public static SchedulerBuilder AddJobOrbit(this WebApplicationBuilder builder, Action<SchedulerOptions>? configure = null)
    {
        var scheduler = ((IHostApplicationBuilder)builder).AddJobOrbit(configure);
        var dashboard = JobOrbitHostExtensions.GetJobOrbitSection(builder.Configuration).GetSection("Dashboard");
        builder.Services.AddJobOrbitDashboard(configure: dashboard.Bind);
        builder.Services.PostConfigure<AuthorizationOptions>(options =>
        {
            // 宿主可在接入之前或之后声明同名策略，均优先于默认管理员角色。
            if (UseHost(builder.Configuration) && options.GetPolicy("SchedulerAdmin") == null)
                options.AddPolicy("SchedulerAdmin", policy => policy.RequireAuthenticatedUser().RequireRole("SchedulerAdmin"));
        });
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Insert(0, new JobOrbitEnumConverter()));
        return scheduler;
    }

    private static bool UseHost(IConfiguration configuration) =>
        string.Equals(JobOrbitHostExtensions.GetJobOrbitSection(configuration)["Authentication:Mode"], "Host", StringComparison.OrdinalIgnoreCase);

    /// <summary>默认映射内置认证和初始化页面，只有显式选择 Host 时才使用已有认证策略。</summary>
    /// <param name="app">已构建的应用。</param>
    /// <returns>当前应用。</returns>
    public static WebApplication MapJobOrbit(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<DashboardOptions>();
        if (!options.Enabled) return app;
        if (!UseHost(app.Configuration))
        {
            DashboardExtensions.MapBuiltInDashboard(app, JobOrbitHostExtensions.GetJobOrbitSection(app.Configuration).GetSection("Authentication"));
            return app;
        }
        if (app.Services.GetService<IAuthenticationSchemeProvider>() == null)
            throw new InvalidOperationException("JobOrbit 管理面板需要宿主认证，请配置 AddAuthentication，或在只运行调度器时省略 MapJobOrbit。");
        app.MapJobOrbitDashboard();
        return app;
    }

    /// <summary>面板和推送协议使用枚举名，只转换 JobOrbit 的公共模型，避免改变宿主业务枚举的 JSON 格式。</summary>
    private sealed class JobOrbitEnumConverter : JsonConverterFactory
    {
        private readonly JsonStringEnumConverter _names = new();

        /// <summary>只接受调度契约程序集定义的枚举。</summary>
        /// <param name="typeToConvert">序列化器正在处理的类型。</param>
        /// <returns>是否由面板枚举转换器处理。</returns>
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsEnum && typeToConvert.Assembly == typeof(JobStatus).Assembly;

        /// <summary>复用框架的字符串枚举转换器，保持管理接口和 SSE 的枚举格式一致。</summary>
        /// <param name="typeToConvert">已通过契约筛选的枚举。</param>
        /// <param name="options">宿主的序列化参数。</param>
        /// <returns>对应类型的转换器。</returns>
        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            _names.CreateConverter(typeToConvert, options);
    }
}
