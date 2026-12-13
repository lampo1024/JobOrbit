using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace EventScheduler.AdminApi.Remote;

/// <summary>宿主注册的可信执行器。业务表单只提供参数，不能指定网络目标或认证令牌。</summary>
public sealed class RemoteNode
{
    internal string Token { get; }
    internal Uri Endpoint { get; }
    internal int Active;
    internal DateTimeOffset RetryAt;
    public string Name { get; }
    public int Capacity { get; }

    /// <summary>校验执行端完整地址及节点可接收的分片数。</summary>
    /// <param name="name">可写入日志的节点标识。</param><param name="endpoint">接收分片的 HTTPS 地址。</param>
    /// <param name="token">仅由宿主密钥服务提供的独立令牌。</param><param name="capacity">并行上限。</param>
    public RemoteNode(string name, Uri endpoint, string token, int capacity)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || capacity is < 1 or > 256 ||
           !endpoint.IsAbsoluteUri || !(endpoint.Scheme == "https" || endpoint.Scheme == "http" && endpoint.IsLoopback) ||
           endpoint.UserInfo.Length > 0 || endpoint.Query.Length > 0 || endpoint.Fragment.Length > 0 ||
           string.IsNullOrEmpty(token) || token.Length < 32 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_'))
            throw new ArgumentException("远程执行器注册信息无效。");
        (Name, Endpoint, Token, Capacity) = (name, endpoint, token, capacity);
    }
}

/// <summary>一个逻辑分片。同一执行重试或接管时保持 ExecutionId 和 Index 不变，供业务幂等使用。</summary>
public sealed record ShardRequest(Guid ExecutionId, string JobKey, int Index, int Count, int Attempt, JsonElement? Data);
/// <summary>远端确认，派发者仅接受当前尝试和分片的结果。</summary>
public sealed record ShardReceipt(Guid ExecutionId, int Index, int Attempt, string? Result);

/// <summary>供 RemoteJob 使用的共享执行器池。按占用比例选取健康节点，失败冷却后随新请求探测。</summary>
public sealed class RemotePool : IDisposable
{
    private readonly List<RemoteNode> _nodes = [];
    private readonly HttpClient _client;
    private readonly Dictionary<(Guid, int), ShardReceipt> _completed = new();

    /// <summary>默认关闭重定向和 Cookie，避免认证信息被转发。</summary>
    /// <param name="transport">可选宿主传输层，必须禁用重定向。</param>
    public RemotePool(HttpMessageHandler? transport = null)
    {
        _client = new(transport ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 65536 };
    }

    /// <summary>注册或替换同名节点，已派发的分片继续等待原节点。</summary>
    /// <param name="node">从宿主配置读取的节点。</param>
    public void Register(RemoteNode node)
    {
        lock (_nodes) { _nodes.RemoveAll(n => n.Name == node.Name); _nodes.Add(node); }
    }

    /// <summary>摘除节点后停止分配新请求。</summary><param name="name">节点标识。</param>
    public void Remove(string name) { lock (_nodes) _nodes.RemoveAll(n => n.Name == name); }

    /// <summary>按单次尝试派发一个分片。未知结果不在本轮盲目改投，只重试明确拒绝接收的请求。</summary>
    /// <param name="request">分片与执行标识。</param><param name="journal">任务日志。</param>
    /// <param name="ct">取消或超时会中断 HTTP 请求并传递给远端。</param><returns>核验后的回执。</returns>
    public async Task<ShardReceipt> DispatchAsync(ShardRequest request, JobJournal journal, CancellationToken ct)
    {
        var key = (request.ExecutionId, request.Index);
        var rejected = new HashSet<string>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            RemoteNode? node;
            lock (_nodes)
            {
                // 调度器重试时复用同一执行已成功的分片。进程重启后由业务幂等键兜底。
                if (_completed.TryGetValue(key, out var cached)) return cached with { Attempt = request.Attempt };
                var eligible = _nodes.Where(n => !rejected.Contains(n.Name) && n.RetryAt <= DateTimeOffset.UtcNow).ToArray();
                if (eligible.Length == 0) throw new InvalidOperationException("暂无健康执行器。");
                node = eligible.Where(n => n.Active < n.Capacity).MinBy(n => (double)n.Active / n.Capacity);
                if (node != null) node.Active++;
            }
            if (node == null) { await Task.Delay(40, ct); continue; }
            try
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, node.Endpoint) { Content = JsonContent.Create(request) };
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", node.Token);
                journal.Log($"派发分片 {request.Index + 1}/{request.Count} 至 {node.Name}");
                using var response = await _client.SendAsync(message, ct);
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                {
                    rejected.Add(node.Name);
                    lock (_nodes) node.RetryAt = DateTimeOffset.UtcNow.AddSeconds(2);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                var receipt = await response.Content.ReadFromJsonAsync<ShardReceipt>(ct);
                ct.ThrowIfCancellationRequested();
                if (receipt == null || receipt.ExecutionId != request.ExecutionId || receipt.Index != request.Index || receipt.Attempt != request.Attempt)
                    throw new InvalidDataException("收到不匹配的分片回执。");
                lock (_nodes)
                {
                    if (_completed.Count >= 4096) _completed.Remove(_completed.Keys.First());
                    _completed[key] = receipt;
                }
                return receipt;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                lock (_nodes) node.RetryAt = DateTimeOffset.UtcNow.AddSeconds(3);
                throw new InvalidOperationException($"节点 {node.Name} 未确认分片 {request.Index + 1}。");
            }
            finally { lock (_nodes) node.Active--; }
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _client.Dispose();
}

/// <summary>宿主按需注册的分片处理器，复用普通任务的超时、取消、尝试和结果展示。</summary>
public sealed class RemoteJob(RemotePool pool) : IScheduledJob
{
    private sealed record Input(int Shards = 1, JsonElement? Data = null);
    /// <inheritdoc/>
    public async ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken cancellationToken)
    {
        var input = JsonSerializer.Deserialize<Input>(context.PayloadJson ?? "{}", JsonSerializerOptions.Web);
        if (input == null || input.Shards is < 1 or > 64) throw new ArgumentException("分片数应在 1 至 64 之间。");
        var complete = 0;
        var results = new ShardReceipt?[input.Shards];
        await Task.WhenAll(Enumerable.Range(0, input.Shards).Select(async i =>
        {
            try
            {
                results[i] = await pool.DispatchAsync(new(context.ExecutionId, context.JobKey, i, input.Shards, context.Attempt, input.Data),
                    context.Journal, cancellationToken);
                context.Journal.Report(Interlocked.Increment(ref complete) * 100 / input.Shards);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { context.Journal.Log($"分片 {i + 1} 未完成", "ERROR"); }
        }));
        cancellationToken.ThrowIfCancellationRequested();
        context.Journal.SetJsonResult(results);
        if (complete != input.Shards) throw new InvalidOperationException($"已完成 {complete}/{input.Shards} 个分片。");
    }
}
