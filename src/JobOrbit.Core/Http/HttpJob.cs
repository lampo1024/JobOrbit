using System.Diagnostics;

namespace JobOrbit;

/// <summary>HTTP 测试与正式执行共享的结果，不把业务响应原文带入日志。</summary>
public sealed record HttpJobResult(int StatusCode, bool Success, long DurationMs, string Message, string? Preview = null, bool Retry = true)
{
    /// <summary>下游建议的最短等待时间，由调度计时队列执行，等待期间释放 Worker。</summary>
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>
/// 内置 HTTP 任务处理器。每次调度尝试只发起一次调用，超时、重试和取消均由工作线程管理。
/// 单例复用连接池，每个请求独立构造，避免在不同任务间共享认证信息。
/// </summary>
[JobOrbitIgnore] // 内置处理器必须由 AddHttpJob 连同来源限制和参数校验器一起注册。
public sealed class HttpJob(HttpJobOptions options, Microsoft.Extensions.Configuration.IConfiguration? configuration = null) : IScheduledJob, IDisposable
{
    private readonly HttpClient _client = new(new SocketsHttpHandler
    {
        // 只访问宿主明确允许的目标，不跟随响应跳转或复用上次请求的 Cookie。
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>按执行快照发送请求，检查 HTTP 2xx 及可选的业务条件，按尝试记录脱敏请求及可选的响应正文。</summary>
    /// <param name="context">调度器交付的参数快照和跨重试保持不变的执行标识。</param>
    /// <param name="cancellationToken">关联宿主停止、手动取消和本次超时的令牌。</param>
    /// <returns>完成状态和业务条件检查后结束的异步任务。</returns>
    public async ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        context.Journal.Log("正在发起 HTTP 请求");
        var result = await SendAsync(context, cancellationToken, capture: true);
        context.Journal.SetResultSummary($"HTTP {result.StatusCode} · {result.DurationMs} ms · {result.Message}");
        if (!result.Success) throw new HttpAttemptException($"HTTP 请求返回状态码 {result.StatusCode}，{result.Message}", result.Retry, result.StatusCode, retryAfter: result.RetryAfter);
    }

    /// <summary>手动测试仅发送一次，不进入调度队列或自动重试。</summary>
    /// <param name="payload">未保存的请求配置。</param><param name="key">测试用任务标识。</param>
    /// <param name="ct">调用端取消令牌。</param><returns>响应状态、耗时和业务判定。</returns>
    public async Task<HttpJobResult> TestAsync(string payload, string? key, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        key = string.IsNullOrWhiteSpace(key) ? "preview" : key;
        TriggerCalculator.ValidateKey(key, "JobKey");
        TriggerCalculator.ValidateJson(payload);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try { return await SendAsync(new(Guid.NewGuid(), Guid.Empty, null, key, "test", now, now, 1, payload), timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SchedulerValidationException("请求测试超过 15 秒。"); }
        catch (HttpRequestException ex) { throw new SchedulerValidationException(ex.Message); }
    }

    private async Task<HttpJobResult> SendAsync(JobExecutionContext context, CancellationToken ct, bool capture = false)
    {
        using var request = options.CreateRequest(context.PayloadJson, context);
        // 这是下游已使用的幂等键，改名会让跨版本重试失去去重能力。
        request.Headers.Add("X-EventScheduler-Execution-Id", context.ExecutionId.ToString("D"));
        if (!request.Options.TryGetValue(HttpRequestPolicy.Key, out var policy)) throw new InvalidOperationException("缺少 HTTP 策略。");
        var inject = policy.Prepare(request, configuration, context.JobKey);
        // 手动测试不生成执行历史。正式执行在发出请求前记录，失败时也保留现场。
        if (capture) await HttpRequestCapture.RecordAsync(request, context.Journal, ct);
        inject();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (policy.TimeoutSeconds > 0) deadline.CancelAfter(TimeSpan.FromSeconds(policy.TimeoutSeconds));
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            // 凭据认证的接口可能原样回显密钥，默认禁止保存或预览其响应正文。
            var save = policy.Credential == null && request.Options.TryGetValue(HttpJobOptions.SaveResponse, out var enabled) && enabled;
            var check = request.Options.TryGetValue(HttpJobOptions.Condition, out var rule) && response.IsSuccessStatusCode;
            var (success, message) = await HttpJobResponse.ProcessAsync(response, save ? context.Journal : null,
                check ? rule : null, deadline.Token);
            var status = (int)response.StatusCode;
            var statusFailure = !response.IsSuccessStatusCode || policy.SuccessStatus.HasValue && policy.SuccessStatus != status;
            if (policy.SuccessStatus.HasValue && policy.SuccessStatus != status) { success = false; message = "状态码与期望不符"; }
            var retry = statusFailure ? (policy.RetryStatuses?.Contains(status) ?? true) : policy.RetryBusiness;
            if (capture && !save) message += " · 已关闭正文记录";
            // HTTP 日期按响应的服务器时钟换算，秒数和日期都只允许延长本地退避。
            var hint = response.Headers.RetryAfter;
            var wait = hint?.Delta ?? (hint?.Date - (response.Headers.Date ?? DateTimeOffset.UtcNow));
            return new(status, success, watch.ElapsedMilliseconds, message,
                !capture && save ? context.Journal.Snapshot().Result : null, retry)
            { RetryAfter = !success && retry && wait > TimeSpan.Zero ? wait : null };
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new HttpAttemptException("HTTP 独立请求超时。", policy.RetryTimeout, timedOut: true);
        }
        catch (HttpRequestException ex)
        {
            throw new HttpAttemptException($"HTTP 请求失败（{ex.HttpRequestError}）。", policy.RetryNetwork);
        }
    }

    /// <summary>依赖注入容器停止时释放处理器专用的连接池。</summary>
    public void Dispose() => _client.Dispose();
}
