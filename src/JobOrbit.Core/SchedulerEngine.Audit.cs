using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;
namespace JobOrbit;

/// <summary>由管理端授权策略创建，随单写者命令传递，禁止将某个请求的权限保存在引擎实例上。</summary>
public sealed record SchedulerAccess(string Actor, string[] Groups, string[] Permissions)
{
    private static readonly AsyncLocal<SchedulerAccess?> Local = new();
    public static SchedulerAccess? Current => Local.Value;
    public bool Global => Groups.Contains("*");
    // 仅存在于本次写请求的授权快照中，不能缓存到会话或作为授权判断的依据。
    internal AuditClient? Client { get; init; }
    /// <summary>检查当前授权是否包含指定操作。</summary>
    /// <param name="permission">操作名称。</param><returns>显式授权或全权时为真。</returns>
    public bool Allows(string permission) => Permissions.Contains("*") || Permissions.Contains(permission);
    /// <summary>任务所属分组在服务端按原始名称精确匹配。</summary>
    /// <param name="group">任务分组。</param><returns>是否允许访问。</returns>
    public bool Contains(string group) => Global || Groups.Contains(group, StringComparer.Ordinal);

    /// <summary>为当前异步调用设置授权，退出时恢复原上下文。</summary>
    /// <param name="access">已核验的访问范围，宿主内部任务为空。</param><returns>作用域句柄。</returns>
    public static IDisposable Enter(SchedulerAccess? access)
    {
        var previous = Local.Value;
        Local.Value = access;
        return new AccessScope(previous);
    }

    /// <summary>防止运行完一个请求后影响后续命令。</summary>
    private sealed class AccessScope(SchedulerAccess? previous) : IDisposable
    {
        /// <summary>释放当前命令的权限快照。</summary>
        public void Dispose() => Local.Value = previous;
    }
}

/// <summary>由 API 转换为拒绝访问结果，禁止暴露其他分组的任务详情。</summary>
public sealed class SchedulerAccessDeniedException : Exception;

/// <summary>配置历史仅暴露脱敏副本，回滚使用受保护的服务端原件。</summary>
public sealed record JobRevision(Guid Id, long? Version, DateTimeOffset AtUtc, string Actor, JobDefinition Definition, bool ParametersChanged, int ParameterSet)
{
    public string Action { get; init; } = "";
    public long CurrentVersion { get; init; }
    public long? OlderThan { get; init; }
}

/// <summary>触发器版本只返回可展示的规则，自定义配置使用本次查询内的编号对比。</summary>
public sealed record TriggerRevision(Guid Id, long? Version, DateTimeOffset AtUtc, string Actor, TriggerDefinition Definition, int ParameterSet);

/// <summary>配置历史与审计通过 StoreChange 共用本地事务。权限检查在单写者读取当前对象后执行。</summary>
public sealed partial class SchedulerEngine
{
    private readonly IDataProtector? _configKeys;
    private static bool Visible(JobRecord job) => SchedulerAccess.Current?.Contains(job.Definition.Group) != false;
    private static void CheckGroup(string group)
    {
        if (SchedulerAccess.Current?.Contains(group) == false) throw new SchedulerAccessDeniedException();
    }
    private ExecutionRecord? CheckExecution(ExecutionRecord? row)
    {
        if (row != null)
        {
            GetJob(row.JobId);
            CheckGroup(row.Snapshot.Group);
        }
        return row;
    }

    // 仅在接管旧存储后首次变更时补存旧定义，后续版本已经随上一次提交保存。
    private readonly HashSet<Guid> _versionedJobs = [];

    private StoreChange CaptureChanges(StoreChange change, long? restoredFrom)
    {
        if (_store is not IManagementHistory || _configKeys is null ||
            (change.Jobs == null && change.Triggers == null)) return change;
        var actor = SchedulerAccess.Current?.Actor ?? "system";
        var entries = new List<ManagementEntry>(change.Entries ?? []);
        // 触发器每次调度也更新版本。只保留用户可配置的定义变更，避免高频任务生成等量审计。
        foreach (var job in change.Jobs ?? [])
        {
            var old = _jobs.GetValueOrDefault(job.Id);
            var protector = _configKeys.CreateProtector(job.Id.ToString("N"));
            if (_versionedJobs.Add(job.Id) && old != null)
                entries.Add(new(Guid.NewGuid(), old.UpdatedAtUtc, "system", "修改前", job.Id, true, Version: old.Version,
                    ProtectedConfig: protector.Protect(JsonSerializer.Serialize(old.Definition))));
            // 版本号也随状态变更递增。保存同一份定义便于连续比对，但回滚绝不改变启停状态。
            var action = restoredFrom.HasValue ? $"回滚自 v{restoredFrom}" : old == null ? "创建任务" :
                old.Status == JobStatus.Deleted ? "从回收站恢复" : old.Status == job.Status ? "修改任务" :
                job.Status switch { JobStatus.Active => "启用任务", JobStatus.Deleted => "移入回收站", _ => "暂停任务" };
            entries.Add(new(Guid.NewGuid(), Now, actor, action, job.Id, true, job.PauseReason, job.Version,
                protector.Protect(JsonSerializer.Serialize(job.Definition))));
        }
        foreach (var rule in change.Triggers ?? [])
        {
            var old = _triggers.GetValueOrDefault(rule.Id);
            if (old != null && old.Definition != rule.Definition)
                entries.Add(new(Guid.NewGuid(), Now, actor, "规则修改前", rule.Id, true, "任务 " + rule.JobId, old.Version,
                    _configKeys.CreateProtector(rule.Id.ToString("N")).Protect(JsonSerializer.Serialize(old.Definition))));
            if (old?.Definition != rule.Definition || old.Status != rule.Status)
                entries.Add(new(Guid.NewGuid(), Now, actor, old == null ? "创建触发器" : old.Status != rule.Status ? "触发器状态 " + rule.Status : "修改触发器",
                    rule.Id, true, "任务 " + rule.JobId, rule.Version,
                    _configKeys.CreateProtector(rule.Id.ToString("N")).Protect(JsonSerializer.Serialize(rule.Definition))));
        }
        return entries.Count == 0 ? change : change with { Entries = entries };
    }

    /// <summary>为宿主允许的通知渠道保存动态启停状态，重启时先恢复再投递消息。</summary>
    /// <param name="name">渠道名。</param><param name="enabled">是否恢复。</param><param name="ct">请求令牌。</param>
    /// <returns>已生效的状态。</returns>
    public Task<bool> SetChannelAsync(string name, bool enabled, CancellationToken ct) => SendAsync<bool>(async s =>
    {
        var channel = s._options.Channels.SingleOrDefault(c => c.Name == name && c.Enabled);
        if (channel == null || s._store is not IManagementHistory) throw new SchedulerValidationException("渠道未获宿主授权或不支持持久化。");
        await s.CommitAsync(new(Entries: [new(Guid.NewGuid(), s.Now, SchedulerAccess.Current?.Actor ?? "system", "渠道开关", channel.ChannelId, true, enabled ? "恢复" : "暂停")]));
        channel.Suspended = !enabled;
        return channel.Available;
    }, ct);

    /// <summary>记录估算基线，供管理员对比不同时点的数据及索引增长量。</summary>
    /// <param name="ct">请求取消令牌。</param><returns>持久化的测量值。</returns>
    public async Task<StorageFootprint[]> SampleSpaceAsync(CancellationToken ct)
    {
        if (_store is not IHistoryMaintenance metrics || _store is not IManagementHistory)
            throw new SchedulerValidationException("当前存储不支持空间采样。");
        var values = await metrics.SpaceAsync(ct);
        if (values.Length == 0) throw new SchedulerValidationException("未获取到表空间。");
        return await SendAsync<StorageFootprint[]>(async s =>
        {
            var time = s.Now;
            await s.CommitAsync(new(Entries: values.Select(v => new ManagementEntry(Guid.NewGuid(), time,
                SchedulerAccess.Current?.Actor ?? "system", "空间基线", null, true, JsonSerializer.Serialize(v))).ToArray()));
            return values;
        }, ct);
    }

    // 首装登录发生在数据库建表之前。限制未落盘事件数，运行时同时最多向引擎邮箱投递一条待处理的审计命令。
    private readonly Queue<ManagementEntry> _identityEvents = new();
    private Command<bool>? _identityBatch;
    private bool _identityStorageReady;
    private long _lostIdentityEvents;

    /// <summary>接收内置身份认证事件，首装期间先暂存。身份校验的结果不受存储超时影响。</summary>
    /// <param name="actor">已经规范化的操作人或尝试登录的账号。</param>
    /// <param name="action">固定操作名称。</param><param name="success">操作是否成功。</param>
    /// <param name="reason">预定义的失败原因。</param><param name="client">请求来源摘要。</param>
    /// <returns>等待已受理批次写入，最多两秒。超时不取消已入队事件。</returns>
    internal async Task AuditIdentityAsync(string actor, string action, bool success, string? reason, AuditClient client)
    {
        if (_store is not IManagementHistory) return;
        Task? completion = null;
        lock (_identityEvents)
        {
            if (!_closing && !_faulted && _identityEvents.Count < 128)
            {
                if (!_identityStorageReady)
                {
                    _identityEvents.Enqueue(new(Guid.NewGuid(), Now, actor, action, null, success, reason) { Client = client });
                    return;
                }
                if (_identityBatch == null)
                {
                    var batch = new Command<bool>(s => s.FlushIdentityEventsAsync());
                    if (_mailbox.Writer.TryWrite(batch)) _identityBatch = batch;
                }
                if (_identityBatch != null)
                {
                    _identityEvents.Enqueue(new(Guid.NewGuid(), Now, actor, action, null, success, reason) { Client = client });
                    completion = _identityBatch.Completion.Task;
                }
            }
        }
        if (completion == null) { ReportAuditLoss(1); return; }
        try { await completion.WaitAsync(TimeSpan.FromSeconds(2)); }
        catch (TimeoutException) { /* 优先返回既有认证结果，命令仍由调度器负责提交。 */ }
        catch (Exception) when (_closing || _faulted || _stop.IsCancellationRequested) { ReportAuditLoss(1); }
    }

    // 由唯一写线程取走快照，网络和磁盘 I/O 不占用登录请求的队列锁。
    private async ValueTask<bool> FlushIdentityEventsAsync()
    {
        ManagementEntry[] rows;
        lock (_identityEvents)
        {
            _identityStorageReady = true;
            _identityBatch = null;
            if (_identityEvents.Count == 0) return true;
            rows = _identityEvents.ToArray();
            _identityEvents.Clear();
        }
        try
        {
            await CommitAsync(new(Entries: rows));
            return true;
        }
        catch (Exception)
        {
            // 仅包含独立审计记录，未修改内存调度状态。不能因审计写入失败使宿主停止派发任务。
            ReportAuditLoss(rows.Length);
            return false;
        }
    }

    // 大量失败请求不能连带产生无界宿主日志。首次丢失及后续每跨越 1024 条告警一次。
    private void ReportAuditLoss(int count)
    {
        var lost = Interlocked.Add(ref _lostIdentityEvents, count);
        if (lost == count || lost / 1024 != (lost - count) / 1024)
            WorkLog.Write("审计", $"身份审计队列繁忙或写入失败，本次运行累计 {lost} 条未确认写入。",
                level: Microsoft.Extensions.Logging.LogLevel.Warning);
    }

    /// <summary>记录操作命令的成功与拒绝结果，不采集原始请求体或 URL 参数。</summary>
    /// <param name="action">固定动作名称。</param><param name="target">对象标识。</param>
    /// <param name="success">是否受理。</param><param name="reason">安全摘要。</param><returns>提交任务。</returns>
    public Task AuditAsync(string action, Guid? target, bool success, string? reason = null)
        => _store is not IManagementHistory ? Task.CompletedTask : SendAsync<bool>(async s =>
        {
            await s.CommitAsync(new(Entries: [new(Guid.NewGuid(), s.Now, SchedulerAccess.Current?.Actor ?? "system", action, target, success, reason)]));
            return true;
        }, CancellationToken.None);

    /// <summary>按版本倒序返回已授权配置，历史参数只在服务端按内容分组。</summary>
    /// <param name="jobId">目标任务。</param><param name="ct">取消令牌。</param>
    /// <param name="beforeVersion">更早版本的排他上界。</param><returns>当前版本及一页脱敏历史。</returns>
    public async Task<JobRevision[]> RevisionsAsync(Guid jobId, CancellationToken ct, long? beforeVersion = null)
    {
        var job = await SendAsync<JobRecord>(s => ValueTask.FromResult(s.GetJob(jobId)), ct);
        if (_store is not IManagementHistory history || _configKeys == null) return [];
        var rows = await history.ReadManagementAsync(new(Target: jobId, Revisions: true) { BeforeVersion = beforeVersion }, ct);
        var current = await SendAsync<JobRecord>(s => ValueTask.FromResult(s.GetJob(jobId)), ct);
        if (job.Version != current.Version) throw new SchedulerValidationException("任务已更新，请刷新版本历史。");
        var list = new List<JobRevision>();
        var parameters = new List<string?> { job.Definition.PayloadJson };
        // 旧库没有当前快照，或正在浏览更早一页时，仍提供当前配置作为比较基准。
        if (rows.All(x => x.Version != job.Version))
            list.Add(new(Guid.Empty, job.Version, job.UpdatedAtUtc, "—", job.Definition with { PayloadJson = null }, false, 1)
                { Action = "当前配置", CurrentVersion = job.Version });
        foreach (var group in rows.GroupBy(x => x.Version).OrderByDescending(g => g.Key))
        {
            var entry = group.FirstOrDefault(r => r.Action != "修改前") ?? group.First();
            var d = ReadDefinition(entry, jobId);
            if (SchedulerAccess.Current?.Contains(d.Group) == false) continue;
            if (!parameters.Contains(d.PayloadJson)) parameters.Add(d.PayloadJson);
            list.Add(new(entry.Id, entry.Version, entry.AtUtc, entry.Actor, d with { PayloadJson = null },
                d.PayloadJson != job.Definition.PayloadJson, parameters.IndexOf(d.PayloadJson) + 1)
                { Action = entry.Action, CurrentVersion = job.Version });
        }
        if (rows.Length == 100 && list.Count > 0 && rows.Min(x => x.Version) is > 1 and var cursor)
            list[0] = list[0] with { OlderThan = cursor };
        return list.ToArray();
    }

    /// <summary>从受保护的历史中提取规则差异，验证任务当前归属，避免返回自定义参数原件。</summary>
    /// <param name="id">触发器标识。</param><param name="ct">请求令牌。</param><returns>最近变更的规则版本。</returns>
    public async Task<TriggerRevision[]> TriggerRevisionsAsync(Guid id, CancellationToken ct)
    {
        await SendAsync<JobRecord>(s => ValueTask.FromResult(s.GetJob(s.GetTrigger(id).JobId)), ct);
        if (_store is not IManagementHistory history || _configKeys == null) return [];
        var rows = await history.ReadManagementAsync(new(Target: id, Revisions: true), ct);
        var parameters = new List<string?>();
        var key = _configKeys.CreateProtector(id.ToString("N"));
        try
        {
            return rows.DistinctBy(e => e.Version).Select(e =>
            {
                var d = JsonSerializer.Deserialize<TriggerDefinition>(key.Unprotect(e.ProtectedConfig!))!;
                if (!parameters.Contains(d.CustomConfigJson)) parameters.Add(d.CustomConfigJson);
                return new TriggerRevision(e.Id, e.Version, e.AtUtc, e.Actor, d with { CustomConfigJson = null }, parameters.IndexOf(d.CustomConfigJson) + 1);
            }).ToArray();
        }
        catch (System.Security.Cryptography.CryptographicException)
        { throw new SchedulerValidationException("无法解密规则历史，请核对密钥环。"); }
    }

    private JobDefinition ReadDefinition(ManagementEntry entry, Guid jobId)
    {
        try
        {
            return JsonSerializer.Deserialize<JobDefinition>(_configKeys!.CreateProtector(jobId.ToString("N")).Unprotect(entry.ProtectedConfig!))!;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            throw new SchedulerValidationException("无法解密历史版本，请核对应用标识及密钥环。");
        }
    }

    /// <summary>将原配置重新校验并提交为新版本，拒绝覆盖其他用户已保存的编辑。</summary>
    /// <param name="id">任务标识。</param><param name="entryId">历史标识。</param>
    /// <param name="expectedVersion">当前表单版本。</param><param name="ct">取消令牌。</param><returns>新版本号。</returns>
    public async Task<long> RestoreAsync(Guid id, Guid entryId, long expectedVersion, CancellationToken ct)
    {
        if (_store is not IManagementHistory history || _configKeys == null) throw new SchedulerValidationException("当前存储不支持版本回滚。");
        await SendAsync<JobRecord>(s => ValueTask.FromResult(s.ExistingJob(id)), ct);
        var entry = (await history.ReadManagementAsync(new(Target: id, EntryId: entryId, Revisions: true), ct)).SingleOrDefault()
            ?? throw new SchedulerValidationException("找不到该配置版本。");
        if (entry.Version == null || entry.Version >= expectedVersion)
            throw new SchedulerValidationException("请选取早于当前版本的历史配置。");
        var definition = ReadDefinition(entry, id);
        return await SendAsync<long>(async s =>
            (await s.SaveDefinitionAsync(id, definition, expectedVersion, entry.Version)).Version, ct);
    }
}
