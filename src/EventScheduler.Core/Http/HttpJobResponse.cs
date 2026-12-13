using System.Text;
using System.Text.Json;

namespace EventScheduler;

/// <summary>HTTP 处理器与测试请求共享一次响应读取和业务校验。仅正式执行传入日志以保留正文。</summary>
internal static class HttpJobResponse
{
    // 同一上限适用于已知长度与分块响应。必须先读取完整 JSON 才能对嵌套字段做脱敏。
    private const int MaxBytes = 256 * 1024;

    /// <summary>按状态和业务条件判定请求，同时在允许时保存文本或结构化结果。</summary>
    /// <param name="response">当前唯一一次 HTTP 调用的响应。</param>
    /// <param name="journal">执行尝试的日志，测试请求或关闭记录时为空。</param>
    /// <param name="condition">仅在 2xx 响应上执行的可选字段检查。</param>
    /// <param name="ct">任务取消和超时令牌。</param><returns>业务判定和无正文的摘要。</returns>
    internal static async Task<(bool Success, string Note)> ProcessAsync(HttpResponseMessage response,
        JobJournal? journal, (string Path, string Expected)? condition, CancellationToken ct)
    {
        var ok = response.IsSuccessStatusCode;
        var basic = ok ? "请求成功" : "状态码不在 2xx 范围内";
        (bool, string) Missing(string reason) => condition.HasValue ? (false, reason) : (ok, basic + " · " + reason);
        if (journal is null && condition is null) return (ok, basic);
        var headers = response.Content.Headers;
        if (response.RequestMessage?.Method == HttpMethod.Head || headers.ContentLength == 0 ||
            response.StatusCode is System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.NotModified)
            return Missing("无响应正文");
        var media = headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
        var json = media == "application/json" || media.EndsWith("+json", StringComparison.Ordinal);
        var text = media.StartsWith("text/", StringComparison.Ordinal) || media is "application/xml" or "application/x-www-form-urlencoded"
            || media.EndsWith("+xml", StringComparison.Ordinal);
        if (condition is null && !json && !text && media.Length > 0) return Missing("非文本响应，未保存正文");
        if (headers.ContentLength > MaxBytes) return Missing("响应超过 256 KB，未保存正文");

        string body;
        try
        {
            // 记录正文属于附加工作。只校验状态码的任务不能因为下载结果失败而触发新的业务请求。
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (!condition.HasValue) budget.CancelAfter(TimeSpan.FromSeconds(3));
            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token);
            var bytes = new byte[(int)(headers.ContentLength ?? MaxBytes) + 1];
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: budget.Token);
            if (length > MaxBytes) return Missing("响应超过 256 KB，未保存正文");
            if (length == 0) return Missing("无响应正文");
            var encoding = headers.ContentType?.CharSet is { Length: > 0 } charset
                ? Encoding.GetEncoding(charset.Trim('"'), EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                : new UTF8Encoding(false, true);
            body = encoding.GetString(bytes, 0, length).TrimStart('\uFEFF');
            if (body.Contains('\0')) return Missing("非文本响应，未保存正文");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Missing("读取正文超时"); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or ArgumentException or NotSupportedException)
        {
            ct.ThrowIfCancellationRequested();
            return Missing("无法读取响应正文");
        }
        if (body.Length == 0) return Missing("无响应正文");
        var first = body.AsSpan().TrimStart();
        var looksJson = !first.IsEmpty && first[0] is '{' or '[';
        if (!json && !looksJson && condition is null)
        {
            journal?.SetResult(ExecutionRedaction.Text(body));
            return (ok, basic);
        }
        try
        {
            using var document = JsonDocument.Parse(body);
            var value = document.RootElement;
            journal?.SetJsonResult(value);
            if (condition is not { } rule) return (ok, basic);
            foreach (var part in rule.Path.Split('.'))
            {
                if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(part, out value))
                    return (false, "响应中缺少指定字段");
            }
            var actual = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
            return actual == rule.Expected ? (true, "业务条件匹配") : (false, "业务条件不匹配");
        }
        catch (JsonException)
        {
            if (!json && !looksJson && text) journal?.SetResult(ExecutionRedaction.Text(body));
            return Missing("响应不是有效的 JSON");
        }
    }
}
