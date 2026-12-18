using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JobOrbit;

/// <summary>告警消息仅含任务和执行标识、分类及统计，避免向通知渠道发送业务参数。</summary>
public sealed record SchedulerAlert(Guid JobId, string JobKey, Guid ExecutionId, string Reason, int Failures, DateTimeOffset AtUtc,
    DateTimeOffset? FirstUtc = null, int Occurrences = 1, bool Muted = false);

/// <summary>接收调度器提交后的执行结果，按任务合并告警。通知发送与调度循环隔离。</summary>
public sealed class SchedulerAlerts(SchedulerOptions options, ILogger<SchedulerAlerts> logger, IEnumerable<ISchedulerAlertSink> sinks) : BackgroundService
{
    private RuntimePolicy _policy = SchedulerEngine.HostPolicy(options);

    /// <summary>仅在单写者线程切换告警策略，停用阈值时清理相应的越界标记。</summary>
    /// <param name="policy">调度器已验证并持久化的生效策略。</param>
    internal void ApplyPolicy(RuntimePolicy policy)
    {
        if (policy.AlertQueueThreshold == 0) _health.Remove((Guid.Empty, "等待队列积压"));
        if (policy.AlertDelaySeconds == 0 && _policy.AlertDelaySeconds != 0)
            foreach (var key in _health.Keys.Where(k => k.Item2 == "调度延迟过高" && _rules.GetValueOrDefault(k.Item1)?.DelaySeconds == null).ToArray())
                _health.Remove(key);
        _policy = policy;
    }

    private readonly Dictionary<Guid, JobAlerts> _rules = new();
    private readonly Dictionary<Guid, string> _owners = new();
    private readonly HashSet<Guid> _watched = [];
    private readonly Dictionary<(Guid, string), (DateTimeOffset First, int Count)> _incidents = new();
    private static readonly JsonSerializerOptions AlertJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    internal bool HasWatch => options.AlertNoSuccessMinutes > 0 || _watched.Count > 0;

    /// <summary>在调度器应用配置时更新索引，未配置观察窗口时不增加空闲轮询。</summary>
    /// <param name="job">最新任务。</param>
    internal void Configure(JobRecord job)
    {
        if (job.Definition.Owner is { } owner) _owners[job.Id] = owner;
        else _owners.Remove(job.Id);
        _rules.Remove(job.Id);
        _watched.Remove(job.Id);
        if (job.Definition.Alerts is { } rule)
        {
            _rules[job.Id] = rule;
            if (rule.Enabled && rule.NoSuccessMinutes > 0 && job.Status == JobStatus.Active) _watched.Add(job.Id);
        }
    }

    /// <summary>仅对宿主预配置的启用渠道发送一次不含业务数据的连通性测试。</summary>
    /// <param name="name">渠道名。</param><param name="ct">请求取消令牌。</param><returns>目标确认后完成。</returns>
    public async Task TestChannelAsync(string name, CancellationToken ct)
    {
        var channel = options.Channels.FirstOrDefault(c => c.Available && c.Name == name)
            ?? throw new SchedulerValidationException("未找到可用渠道。");
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try { await channel.SendAsync(client, new(Guid.Empty, "scheduler", Guid.NewGuid(), "通知渠道测试", 0, DateTimeOffset.UtcNow), limit.Token); }
        catch (Exception) when (!ct.IsCancellationRequested) { throw new SchedulerValidationException("渠道未确认接收，请检查网络、认证及接收方。"); }
    }

    private readonly Queue<ManagementEntry> _pending = new();
    private readonly Dictionary<(Guid, string), DateTimeOffset> _health = new();
    private readonly Dictionary<Guid, DateTimeOffset> _success = new();

    /// <summary>仅由单写者取走本轮告警，持久化后可跨重启查询。</summary>
    /// <returns>未提交的告警元数据。</returns>
    internal ManagementEntry[] Drain()
    {
        var pending = _pending.ToArray();
        _pending.Clear();
        return pending;
    }

    /// <summary>告警阈值越过和恢复时各生成一次事件。</summary>
    /// <param name="job">目标任务，队列告警为空。</param><param name="reason">事件类型。</param>
    /// <param name="problem">是否超限。</param><param name="now">采样时间。</param>
    internal void Health(JobRecord? job, string reason, bool problem, DateTimeOffset now)
    {
        var id = job?.Id ?? Guid.Empty;
        var key = (id, reason);
        if (problem ? !_health.TryAdd(key, now) : !_health.Remove(key)) return;
        Publish(new(id, job?.Definition.Key ?? "scheduler", Guid.NewGuid(), reason + (problem ? "" : " · 已恢复"), 0, now));
    }

    /// <summary>从保留的在线终态恢复最近成功时间，防止重启后重新等待整个观察窗口。</summary>
    /// <param name="rows">启动时按任务聚合的统计。</param>
    internal void RestoreSuccess(IEnumerable<JobStatistics> rows)
    {
        foreach (var row in rows)
            if (row.LastSuccessAtUtc is { } at) _success[row.JobId] = at;
    }

    /// <summary>分别监测尚无成功记录与已有成功后长期未成功的任务，计划暂停时不触发。</summary>
    /// <param name="jobs">内存中的任务集合。</param><param name="now">当前时刻。</param>
    internal void Watch(IEnumerable<JobRecord> jobs, DateTimeOffset now)
    {
        foreach (var job in jobs)
        {
            var hasSuccess = _success.TryGetValue(job.Id, out var last);
            var since = hasSuccess && last > job.UpdatedAtUtc ? last : job.UpdatedAtUtc;
            var minutes = job.Definition.Alerts?.NoSuccessMinutes ?? options.AlertNoSuccessMinutes;
            var overdue = job.Definition.Alerts?.Enabled != false && minutes > 0 && job.Status == JobStatus.Active && (now - since).TotalMinutes >= minutes;
            Health(job, "观察期内无成功记录", overdue && !hasSuccess, now);
            Health(job, "长时间未成功", overdue && hasSuccess, now);
        }
    }

    private readonly Dictionary<Guid, int> _failures = new();
    private readonly Dictionary<(Guid, string), DateTimeOffset> _last = new();
    private readonly Queue<SchedulerAlert> _recent = new();

    /// <summary>清理成功后同步移除进程内的过期告警，防止最近消息列表再次展示已删除的记录。</summary>
    /// <param name="before">本批清理的排他时间上界。</param>
    internal void ExpireBefore(DateTimeOffset before)
    {
        lock (_recent)
        {
            var remaining = _recent.Where(a => a.AtUtc >= before).ToArray();
            _recent.Clear();
            foreach (var item in remaining) _recent.Enqueue(item);
        }
    }
    private readonly Channel<(SchedulerAlert Alert, string? Channel, string? Owner)> _outbox =
        Channel.CreateBounded<(SchedulerAlert, string?, string?)>(256);

    /// <summary>获取当前进程最近的告警，重启后从新的执行结果开始累计。</summary>
    public SchedulerAlert[] Recent { get { lock (_recent) return _recent.Reverse().ToArray(); } }

    /// <summary>每个执行只统计最终结果，自动重试中的失败不重复计数。</summary>
    /// <param name="record">已提交的执行结果。</param><param name="now">完成时间。</param>
    internal void Observe(ExecutionRecord record, DateTimeOffset now)
    {
        var id = record.JobId;
        var count = _failures.GetValueOrDefault(id);
        string reason;
        if (record.Status is ExecutionStatus.Failed or ExecutionStatus.DeadLetter)
        {
            _failures[id] = ++count;
            if (count < (_rules.GetValueOrDefault(id)?.AfterFailures ?? _policy.AlertAfterFailures)) return;
            reason = record.Attempts[^1].Outcome == AttemptOutcome.TimedOut ? "执行超时" :
                record.Status == ExecutionStatus.DeadLetter ? "重试耗尽" : "执行失败";
        }
        else if (record.Status == ExecutionStatus.Succeeded)
        {
            _success[id] = now;
            _failures.Remove(id);
            if (_policy.SlowExecutionSeconds > 0 && record.StartedAtUtc is { } start && (now - start).TotalSeconds >= _policy.SlowExecutionSeconds)
                reason = "执行耗时超限";
            else
            {
                foreach (var key in _last.Keys.Where(k => k.Item1 == id).ToArray())
                {
                    _last.Remove(key);
                    var incident = _incidents[key];
                    _incidents.Remove(key);
                    Publish(new(id, record.Snapshot.Key, record.Id, "已恢复", 0, now, incident.First, incident.Count));
                }
                return;
            }
        }
        else return;
        var incidentKey = (id, reason);
        var state = _incidents.GetValueOrDefault(incidentKey, (now, 0));
        _incidents[incidentKey] = (state.Item1, state.Item2 + 1);
        var suppressed = _last.TryGetValue(incidentKey, out var previous) && now - previous < TimeSpan.FromMinutes(_policy.AlertCooldownMinutes);
        if (!suppressed) _last[incidentKey] = now;
        Publish(new(id, record.Snapshot.Key, record.Id, reason, count, now, state.Item1, state.Item2 + 1), suppressed);
    }

    /// <summary>自动暂停等重要状态变化单独通知，避免被同一任务的失败冷却吞掉。</summary>
    /// <param name="job">目标任务。</param><param name="execution">关联执行。</param>
    /// <param name="reason">原因。</param><param name="count">连续失败数。</param><param name="now">事件时间。</param>
    internal void Notify(JobRecord job, Guid execution, string reason, int count, DateTimeOffset now) =>
        Publish(new(job.Id, job.Definition.Key, execution, reason, count, now));

    private void Publish(SchedulerAlert alert, bool suppressed = false)
    {
        var rule = _rules.GetValueOrDefault(alert.JobId);
        if (rule is { Enabled: false }) return;
        var local = TimeZoneInfo.ConvertTime(alert.AtUtc, TimeZoneInfo.FindSystemTimeZoneById(rule?.TimeZoneId ?? options.AlertTimeZone));
        var start = rule != null ? rule.QuietStart : options.QuietStart;
        var end = rule != null ? rule.QuietEnd : options.QuietEnd;
        var quiet = start is { } from && end is { } to && TimeOnly.FromDateTime(local.DateTime).IsBetween(from, to);
        // 通知静默只阻止新消息入队，保留面板告警和审计记录供管理员追溯。
        alert = alert with { Muted = !_policy.NotificationsEnabled || quiet || suppressed };
        if (!suppressed) lock (_recent)
        {
            if (_recent.Count >= 100) _recent.Dequeue();
            _recent.Enqueue(alert);
        }
        _pending.Enqueue(new(Guid.NewGuid(), alert.AtUtc, "system", "告警", alert.JobId, true, JsonSerializer.Serialize(alert, AlertJson)));
        if (!alert.Muted && !_outbox.Writer.TryWrite((alert, rule?.Channel, _owners.GetValueOrDefault(alert.JobId))))
            logger.LogWarning("通知队列已满，告警仍保留在管理面板。");
    }

    /// <summary>后台串行投递宿主配置的通知，不跟随重定向。</summary>
    /// <param name="stoppingToken">宿主停止令牌。</param><returns>通知服务的生命周期任务。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 宿主直接释放容器时，通道等待的取消也属于正常关闭，不能上报为后台服务故障。
        try { await DeliverAlertsAsync(stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task DeliverAlertsAsync(CancellationToken stoppingToken)
    {
        var channels = options.Channels.Where(c => c.Enabled).ToList();
        if (!string.IsNullOrEmpty(options.AlertWebhook)) channels.Add(new() { Name = "默认 Webhook", Address = options.AlertWebhook });
        using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(8) };
        await foreach (var (alert, selected, owner) in _outbox.Reader.ReadAllAsync(stoppingToken))
        {
            async Task Send(string name, Func<CancellationToken, Task> send)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                deadline.CancelAfter(TimeSpan.FromSeconds(10));
                try { await send(deadline.Token).WaitAsync(deadline.Token); }
                catch (Exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("执行 {ExecutionId} 的告警渠道 {Channel} 投递失败。", alert.ExecutionId, name);
                }
            }
            await Task.WhenAll(channels.Where(c => c.Available && (selected == null || selected == c.Name) &&
                    (c.JobKey == null || c.JobKey == alert.JobKey) && (c.Owner == null || c.Owner == owner))
                .Select(c => Send(c.Name, ct => c.SendAsync(client, alert, ct)))
                .Concat(sinks.Where(_ => selected == null).Select(s => Send(s.GetType().Name, ct => s.SendAsync(alert, ct)))));
        }
    }
}
