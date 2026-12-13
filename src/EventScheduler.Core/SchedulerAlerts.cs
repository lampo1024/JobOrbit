using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EventScheduler;

/// <summary>告警消息仅含任务和执行标识、分类及统计，避免向通知渠道发送业务参数。</summary>
public sealed record SchedulerAlert(Guid JobId, string JobKey, Guid ExecutionId, string Reason, int Failures, DateTimeOffset AtUtc,
    DateTimeOffset? FirstUtc = null, int Occurrences = 1, bool Muted = false);

/// <summary>接收调度器提交后的执行结果，按任务合并告警。通知发送与调度循环隔离。</summary>
public sealed class SchedulerAlerts(SchedulerOptions options, ILogger<SchedulerAlerts> logger, IEnumerable<ISchedulerAlertSink> sinks) : BackgroundService
{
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
            if (count < (_rules.GetValueOrDefault(id)?.AfterFailures ?? options.AlertAfterFailures)) return;
            reason = record.Attempts[^1].Outcome == AttemptOutcome.TimedOut ? "执行超时" :
                record.Status == ExecutionStatus.DeadLetter ? "重试耗尽" : "执行失败";
        }
        else if (record.Status == ExecutionStatus.Succeeded)
        {
            _success[id] = now;
            _failures.Remove(id);
            if (options.SlowExecutionSeconds > 0 && record.StartedAtUtc is { } start && (now - start).TotalSeconds >= options.SlowExecutionSeconds)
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
        var suppressed = _last.TryGetValue(incidentKey, out var previous) && now - previous < TimeSpan.FromMinutes(options.AlertCooldownMinutes);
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
        alert = alert with { Muted = quiet || suppressed };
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

/// <summary>仅配置了保留天数时启动，避免为未开启清理的调度器引入数据库轮询。</summary>
internal sealed class HistoryRetentionService(SchedulerEngine engine, SchedulerOptions options, TimeProvider clock,
    ILogger<HistoryRetentionService> logger) : BackgroundService
{
    /// <summary>每日批量清理一次，错开启动恢复阶段。</summary>
    /// <param name="stoppingToken">宿主停止令牌。</param><returns>清理服务的生命周期任务。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            long removed = 0;
            if (options.Retention.Count == 0)
                removed = await engine.PruneHistoryAsync(options.HistoryRetentionDays, false, stoppingToken, archive: options.ArchiveHistory);
            else foreach (var category in Enum.GetValues<HistoryCategory>().Where(c => c != HistoryCategory.All))
            {
                var detail = category is not (HistoryCategory.Audit or HistoryCategory.Logs);
                var days = options.Retention.GetValueOrDefault(category, detail ? options.HistoryRetentionDays : 0);
                if (days > 0) removed += await engine.PruneHistoryAsync(days, false, stoppingToken, category, detail && options.ArchiveHistory);
            }
            logger.LogInformation("历史清理完成，共移除 {Count} 条明细。", removed);
            await Task.Delay(TimeSpan.FromDays(1), clock, stoppingToken);
        }
    }
}
