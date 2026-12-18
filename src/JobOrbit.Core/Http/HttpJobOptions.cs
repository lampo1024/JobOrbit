using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace JobOrbit;

/// <summary>
/// 宿主注册 HTTP 处理器时固定的目标范围。管理面板将其呈现为服务选项，
/// 调度器保存任务和 HttpJob 执行快照时均按同一规则构造请求。
/// </summary>
public sealed class HttpJobOptions
{
    /// <summary>HTTP 任务可访问的源地址，包含协议和非默认端口。</summary>
    public IReadOnlyList<string> AllowedOrigins { get; }

    /// <summary>校验宿主配置，避免将带路径的地址误解成只允许某个子目录。</summary>
    /// <param name="allowedOrigins">宿主显式指定的服务源地址。</param>
    internal HttpJobOptions(string[] allowedOrigins)
    {
        ArgumentNullException.ThrowIfNull(allowedOrigins);
        if (allowedOrigins.Length == 0) throw new ArgumentException("HTTP 处理器至少需要一个允许访问的服务地址。");
        var origins = new List<string>();
        foreach (var value in allowedOrigins)
        {
            if (!IsHttpUrl(value, out var uri) || uri.PathAndQuery != "/")
                throw new ArgumentException("HTTP 服务地址必须是仅包含协议、主机和可选端口的源地址。");
            origins.Add(uri.GetLeftPart(UriPartial.Authority));
        }
        AllowedOrigins = origins.Distinct(StringComparer.OrdinalIgnoreCase).ToList().AsReadOnly();
    }

    // 与发送时使用同一个 Uri 实例，避免按字符串前缀比较时忽略实际主机或端口。
    private static bool IsHttpUrl(string? value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? uri) =>
        Uri.TryCreate(value, UriKind.Absolute, out uri) && uri.Scheme is "http" or "https"
        && !string.IsNullOrEmpty(uri.Host) && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0
        && uri.IsWellFormedOriginalString();

    /// <summary>创建和编辑任务时只验证能否构造请求，不触发任何业务调用。</summary>
    /// <param name="payload">HTTP 请求的 JSON 配置。</param>
    internal void ValidatePayload(string? payload)
    {
        using var request = CreateRequest(payload);
    }

    /// <summary>按当前宿主配置重新校验快照，历史任务也无法继续调用已移除的目标。</summary>
    /// <param name="payload">任务定义或执行快照中的 HTTP 请求配置。</param>
    /// <returns>仅供本次尝试使用的请求，由调用方释放。</returns>
    /// <param name="context">实际调度快照，保存时为空。</param>
    internal HttpRequestMessage CreateRequest(string? payload, JobExecutionContext? context = null)
    {
        HttpPayload? data;
        try { data = payload is null ? null : JsonSerializer.Deserialize<HttpPayload>(payload, JsonOptions); }
        catch (JsonException) { throw new SchedulerValidationException("HTTP 参数格式错误，请检查地址、方法、请求头和请求体。"); }
        if (data is not null) data = Expand(data, context);
        if (data is null || !IsHttpUrl(data.Url, out var uri))
            throw new SchedulerValidationException("请输入完整的 HTTP 或 HTTPS 地址，不能包含用户信息或片段。");
        if (!AllowedOrigins.Contains(uri.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase))
            throw new SchedulerValidationException("该服务地址未在宿主的 HTTP 允许列表中。");

        var method = data.Method?.ToUpperInvariant() switch
        {
            "GET" => HttpMethod.Get,
            "HEAD" => HttpMethod.Head,
            "POST" => HttpMethod.Post,
            "PUT" => HttpMethod.Put,
            "PATCH" => HttpMethod.Patch,
            "DELETE" => HttpMethod.Delete,
            _ => throw new SchedulerValidationException("不支持该 HTTP 请求方法。")
        };
        var request = new HttpRequestMessage(method, uri);
        var policy = new HttpRequestPolicy(data.Credential, data.AuthType, data.RequestTimeoutSeconds, data.SuccessStatus,
            data.RetryStatuses, data.RetryNetwork, data.RetryTimeout, data.RetryBusiness);
        policy.Validate();
        request.Options.Set(HttpRequestPolicy.Key, policy);
        request.Options.Set(SaveResponse, data.SaveResponse);
        try
        {
            if (!string.IsNullOrWhiteSpace(data.SuccessPath))
            {
                if (data.SuccessPath.Length > 200 || data.SuccessPath.TrimStart('$', '.').Split('.').Any(string.IsNullOrWhiteSpace)
                    || data.SuccessValue is null || data.SuccessValue.Length > 500)
                    throw new SchedulerValidationException("请填写业务成功字段和预期值，例如 code 和 0。");
                request.Options.Set(Condition, (data.SuccessPath.TrimStart('$', '.'), data.SuccessValue));
            }
            if (data.Headers is not null)
            {
                foreach (var (name, value) in data.Headers)
                {
                    // 连接、寻址和内容长度由传输层生成，避免任务覆盖已校验的请求目标。
                    if (ReservedHeaders.Contains(name) || request.Headers.Contains(name) ||
                        value is null || value.Any(c => c < ' ' || c > '~'))
                        throw new SchedulerValidationException("请求头重复、受保留或含有无效字符。");
                    request.Headers.Add(name, value);
                }
            }
            if (data.Body.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                if (method == HttpMethod.Get || method == HttpMethod.Head)
                    throw new SchedulerValidationException("GET 和 HEAD 请使用查询参数，不能携带请求体。");
                request.Content = CreateContent(data);
            }
            return request;
        }
        catch (Exception ex)
        {
            request.Dispose();
            if (ex is FormatException or InvalidOperationException or ArgumentException)
                throw new SchedulerValidationException("HTTP 请求头无效，请检查名称和值。");
            throw;
        }
    }

    // 仅正式执行读取该选项，测试请求只返回业务判定，不生成执行记录。
    internal static readonly HttpRequestOptionsKey<bool> SaveResponse = new("JobOrbit.SaveResponse");
    internal static readonly HttpRequestOptionsKey<(string Path, string Expected)> Condition = new("JobOrbit.Success");

    // 用计划时刻而非重试时刻展开，保证跨日重试和历史重放使用原业务日期。
    private static HttpPayload Expand(HttpPayload data, JobExecutionContext? context)
    {
        if (string.IsNullOrWhiteSpace(data.TimeZoneId) || !TimeZoneInfo.TryFindSystemTimeZoneById(data.TimeZoneId, out var zone))
            throw new SchedulerValidationException("HTTP 变量的时区无效。");
        var at = TimeZoneInfo.ConvertTime(context?.ScheduledAtUtc ?? DateTimeOffset.UtcNow, zone);
        string Replace(string value, bool encode = false)
        {
            string Escape(string input) => encode ? Uri.EscapeDataString(input) : input;
            var result = value.Replace("${today}", at.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
                .Replace("${yesterday}", at.AddDays(-1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))
                .Replace("${scheduledTime}", Escape(at.ToString("O")))
                .Replace("${jobId}", (context?.JobId ?? Guid.Empty).ToString())
                .Replace("${executionId}", (context?.ExecutionId ?? Guid.Empty).ToString())
                .Replace("${jobKey}", Escape(context?.JobKey ?? "preview"));
            if (result.Contains("${", StringComparison.Ordinal))
                throw new SchedulerValidationException("HTTP 请求中存在未支持的动态变量。");
            return result;
        }
        if (string.IsNullOrWhiteSpace(data.Url)) throw new SchedulerValidationException("请填写 HTTP 请求地址。");
        var body = data.Body;
        if (body.ValueKind == JsonValueKind.String)
            body = JsonSerializer.SerializeToElement(Replace(body.GetString()!));
        else if (body.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            body = JsonSerializer.Deserialize<JsonElement>(Replace(body.GetRawText()));
        return data with
        {
            Url = Replace(data.Url, true),
            Body = body,
            Headers = data.Headers?.ToDictionary(x => x.Key, x => Replace(x.Value ?? throw new SchedulerValidationException("请求头值不能为空。")))
        };
    }

    // 可视化表单保留原始文本，API 客户端还可直接提交 JSON 对象或数组。
    private static StringContent CreateContent(HttpPayload data)
    {
        var mediaType = data.ContentType?.ToLowerInvariant();
        var isText = data.Body.ValueKind == JsonValueKind.String;
        var body = isText ? data.Body.GetString()! : data.Body.GetRawText();
        if (mediaType == "application/json")
        {
            try { using var document = JsonDocument.Parse(body); }
            catch (JsonException) { throw new SchedulerValidationException("HTTP 请求体必须是有效的 JSON。"); }
        }
        else if (!isText || mediaType is not ("text/plain" or "application/x-www-form-urlencoded" or "application/xml"))
            throw new SchedulerValidationException("请求体格式不正确或不受支持。");
        return new StringContent(body, Encoding.UTF8, mediaType);
    }

    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Type", "Content-Length", "Transfer-Encoding", "Connection", "Upgrade",
        "Proxy-Authorization", "Proxy-Connection", "Trailer", "TE", "Expect", "X-EventScheduler-Execution-Id"
    };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    /// <summary>仅从本次独立预约提取重试预算，绝不修改共享 HTTP 任务。</summary>
    /// <param name="json">预约请求参数。</param><returns>未指定时只发送一次。</returns>
    internal static RetryPolicy ReservationPolicy(string json)
    {
        if (json.Length > 65536) throw new SchedulerValidationException("JSON 最大 65536 字符。");
        try { return JsonSerializer.Deserialize<HttpPayload>(json, JsonOptions)?.ReservationRetry ?? new(1); }
        catch (JsonException) { throw new SchedulerValidationException("请检查 HTTP 预约及重试参数。"); }
    }

    /// <summary>HttpJob 与任务表单共用的参数格式，省略方法时执行 GET。</summary>
    private sealed record HttpPayload(string Url, string Method = "GET", Dictionary<string, string>? Headers = null,
        JsonElement Body = default, string ContentType = "application/json",
        string? SuccessPath = null, string? SuccessValue = null, string TimeZoneId = "Asia/Shanghai", bool SaveResponse = true,
        string? Credential = null, string? AuthType = null, int RequestTimeoutSeconds = 0, int? SuccessStatus = null,
        int[]? RetryStatuses = null, bool RetryNetwork = true, bool RetryTimeout = true, bool RetryBusiness = true,
        RetryPolicy? ReservationRetry = null);
}
