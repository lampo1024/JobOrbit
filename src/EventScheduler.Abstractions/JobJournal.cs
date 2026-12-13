using System.Text.Json;

namespace EventScheduler;

/// <summary>单条执行日志，由运行中的处理器追加并在尝试结束时持久化。</summary>
public sealed record JobLog(DateTimeOffset AtUtc, string Message, string Level);

/// <summary>内置 HTTP 处理器发送前生成的脱敏副本，按尝试归档，不用于重放。</summary>
public sealed record HttpRequestReport(string Method, string Url, IReadOnlyDictionary<string, string> Headers,
    string? Body, string? ContentType, bool UrlTruncated, bool HeadersTruncated, bool BodyTruncated);

/// <summary>一次尝试的只读报告，执行详情和历史记录共用。</summary>
public sealed record AttemptReport(IReadOnlyList<JobLog> Logs, int? Progress, string? Result,
    string? ResultSummary = null, bool ResultTruncated = false, string? ResultFormat = null, HttpRequestReport? HttpRequest = null);

/// <summary>工作线程与管理端共享的有界日志。每次尝试独立记录，防止频繁进度更新造成大量数据库写入。</summary>
public sealed class JobJournal(TimeProvider clock)
{
    // 由调度引擎注入轻量通知，不把报告或日志正文交给订阅者。回调均在释放日志锁后调用。
    internal Action? Changed { get; init; }
    private readonly Queue<JobLog> _entries = new();
    private int? _progress;
    // 单次尝试限制结果长度，防止大响应在多次重试及历史查询中无限放大。
    private const int ResultLimit = 16384;
    private string? _result, _summary, _format;
    private bool _truncated;
    private HttpRequestReport? _httpRequest;

    /// <summary>仅接收内置处理器已脱敏的请求副本，实时详情与终态持久化复用同一份记录。</summary>
    /// <param name="request">已脱敏并限制长度的本次实际请求。</param>
    internal void RecordHttpRequest(HttpRequestReport request)
    {
        lock (_entries) _httpRequest = request;
        Changed?.Invoke();
    }

    /// <summary>记录可公开给任务管理员的进度或诊断信息，不应写入敏感参数。</summary>
    /// <param name="message">日志正文，每条最多 512 个字符。</param><param name="level">日志级别。</param>
    public void Log(string message, string level = "INFO")
    {
        lock (_entries)
        {
            if (_entries.Count >= 64) _entries.Dequeue();
            _entries.Enqueue(new(clock.GetUtcNow(), Limit(ExecutionRedaction.Text(message), 512), Limit(ExecutionRedaction.Text(level), 12)));
        }
        Changed?.Invoke();
    }

    /// <summary>更新执行进度。</summary><param name="percent">完成百分比，超出范围时自动收敛。</param>
    public void Report(int percent)
    {
        lock (_entries)
        {
            var value = Math.Clamp(percent, 0, 100);
            if (_progress == value) return;
            _progress = value;
        }
        Changed?.Invoke();
    }

    /// <summary>保存处理器的文本结果，后一次调用覆盖本次尝试中的先前内容。</summary>
    /// <param name="text">返回正文，空值表示没有返回内容。</param>
    public void SetResult(string? text) => StoreResult(text == null ? null : ExecutionRedaction.Text(text), "text");

    /// <summary>补充状态、耗时或无法保存正文的原因，与实际返回值分开显示。</summary>
    /// <param name="summary">不包含敏感业务数据的简短说明。</param>
    public void SetResultSummary(string summary)
    {
        lock (_entries) _summary = Limit(ExecutionRedaction.Text(summary), 512);
        Changed?.Invoke();
    }

    /// <summary>按 JSON 保存结构化返回值，遮盖常用凭证字段后再截取，避免截断破坏脱敏逻辑。</summary>
    /// <typeparam name="T">可由 System.Text.Json 序列化的结果类型。</typeparam>
    /// <param name="value">自定义处理器返回的对象或 HTTP 处理器解析好的 JSON。</param>
    public void SetJsonResult<T>(T value)
    {
        if (value is null) { SetResult(null); return; }
        try
        {
            var root = value is JsonElement json ? json : JsonSerializer.SerializeToElement(value);
            StoreResult(ExecutionRedaction.Json(root), "json");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            // 业务操作可能已提交，不能因结果无法序列化而重复执行。
            SetResult(null);
            SetResultSummary("结果无法序列化，未保存正文");
        }
    }

    private void StoreResult(string? text, string format)
    {
        lock (_entries)
        {
            _truncated = text?.Length > ResultLimit;
            _format = string.IsNullOrEmpty(text) ? null : format;
            _result = _format is null ? null : Limit(text!, ResultLimit);
        }
        Changed?.Invoke();
    }

    /// <summary>生成当前快照，不暴露工作线程仍在修改的队列。</summary><returns>当前尝试的执行报告。</returns>
    public AttemptReport Snapshot() { lock (_entries) return new(_entries.ToArray(), _progress, _result, _summary, _truncated, _format, _httpRequest); }

    private static string Limit(string value, int max) => value.Length <= max ? value :
        value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)];
}
