using Microsoft.Extensions.Configuration;
using System.Text;
namespace JobOrbit;

/// <summary>表单仅保存引用名，凭据的用途、绑定地址与真实值由宿主每次发送前重新解析。</summary>
internal sealed record HttpRequestPolicy(string? Credential, string? AuthType, int TimeoutSeconds, int? SuccessStatus,
    int[]? RetryStatuses, bool RetryNetwork, bool RetryTimeout, bool RetryBusiness)
{
    internal static readonly HttpRequestOptionsKey<HttpRequestPolicy> Key = new("JobOrbit.RequestPolicy");

    /// <summary>校验策略并限制可引用的配置键，禁止跨区段寻址。</summary>
    internal void Validate()
    {
        if (Credential != null && (Credential.Length is < 1 or > 80 ||
            Credential.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') ||
            AuthType is not ("Basic" or "Bearer" or "ApiKeyHeader" or "ApiKeyQuery")))
            throw new SchedulerValidationException("请填写有效的凭据名称和认证方式。");
        if (TimeoutSeconds is < 0 or > 86400 || SuccessStatus is < 200 or > 299 ||
            RetryStatuses is { Length: > 500 } || RetryStatuses?.Any(i => i is < 100 or > 599) == true)
            throw new SchedulerValidationException("请检查 HTTP 超时、成功状态码和重试状态码。");
    }

    /// <summary>生成实际请求或脱敏预览。只有完全匹配宿主绑定的任务、路径及方法才能使用凭据。</summary>
    /// <param name="request">实际消息。</param><param name="configuration">宿主动态配置。</param>
    /// <param name="jobKey">任务标识。</param><returns>记录完掩码请求后再执行的凭据注入操作。</returns>
    internal Action Prepare(HttpRequestMessage request, IConfiguration? configuration, string jobKey)
    {
        if (Credential == null) return static () => { };
        // 只在当前调度配置的专用凭据区解析别名，管理员初始密码等其他区段不能作为凭据来源。
        var section = configuration?.GetSection("JobOrbit").Exists() == true ? "JobOrbit" : "Scheduler";
        var config = configuration?.GetSection(section + ":HttpCredentials:" + Credential);
        var uri = request.RequestUri!;
        var secret = config?["Value"];
        if (config == null || string.IsNullOrWhiteSpace(secret) || config["Type"] != AuthType ||
            config["JobKey"] != jobKey || config["Method"] != request.Method.Method ||
            !Uri.TryCreate(config["Url"], UriKind.Absolute, out var bound) ||
            bound.GetLeftPart(UriPartial.Path) != uri.GetLeftPart(UriPartial.Path) ||
            (uri.Scheme != "https" && !uri.IsLoopback))
            throw new SchedulerValidationException("凭据不可用或不匹配当前任务、方法及目标。");
        if (AuthType is "Basic" or "Bearer")
        {
            if (request.Headers.Authorization != null) throw new SchedulerValidationException("请移除重复的认证头。");
            var value = AuthType == "Basic" ? Convert.ToBase64String(Encoding.UTF8.GetBytes(secret)) : secret;
            if (value.Any(c => c <= ' ' || c > '~')) throw new SchedulerValidationException("认证配置无效。");
            request.Headers.Authorization = new(AuthType, "***");
            return () => request.Headers.Authorization = new(AuthType, value);
        }
        var name = config["Name"];
        if (string.IsNullOrEmpty(name) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new SchedulerValidationException("请检查 API Key 参数名。");
        if (AuthType == "ApiKeyQuery")
        {
            if (uri.Query.TrimStart('?').Split('&').Any(p => string.Equals(System.Net.WebUtility.UrlDecode(p.Split('=')[0]), name, StringComparison.OrdinalIgnoreCase)))
                throw new SchedulerValidationException("查询参数与认证参数重复。");
            var prefix = uri.AbsoluteUri + (uri.Query.Length == 0 ? "?" : "&") + name + "=";
            request.RequestUri = new Uri(prefix + "***");
            return () => request.RequestUri = new Uri(prefix + Uri.EscapeDataString(secret));
        }
        if (!name.StartsWith("X-", StringComparison.OrdinalIgnoreCase) || request.Headers.Contains(name) || secret.Any(c => c < ' ' || c > '~'))
            throw new SchedulerValidationException("API Key 需使用未占用的 X- 请求头。");
        request.Headers.Add(name, "***");
        return () => { request.Headers.Remove(name); request.Headers.Add(name, secret); };
    }
}

/// <summary>明确区分不可重试的 HTTP 业务失败和默认可重试异常。</summary>
internal sealed class HttpAttemptException(string message, bool retry, int? code = null, bool timedOut = false,
    TimeSpan? retryAfter = null) : HttpRequestException(message)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public int? ResponseCode { get; } = code;
    public bool TimedOut { get; } = timedOut;
    public bool Retry { get; } = retry;
}
