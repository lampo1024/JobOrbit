using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;

namespace JobOrbit;

/// <summary>回执与调度执行共用存储提交，按下一次投递时间定位未完成事件。</summary>
internal interface IEventDeliveryStore
{
    /// <summary>读取指定回执或下一个待投事件。</summary>
    /// <param name="id">为空时使用时间索引。</param><param name="ct">停止令牌。</param><returns>持久化信封。</returns>
    Task<EventEnvelope?> ReadEventAsync(Guid? id, CancellationToken ct);
}

/// <summary>只有显式选择可靠发布才写入回执。首次快照后重投只处理未成功的原订阅者。</summary>
public sealed partial class SchedulerEngine
{
    private DateTimeOffset? _eventWake;
    private IEventDeliveryStore DeliveryStore => _store as IEventDeliveryStore ??
        throw new SchedulerValidationException("当前存储不支持可靠事件。");

    // 后台重投不能借用用户的旧登录身份。仅受信任宿主可提交，由当前任务组和规则代数再次约束目标。
    private static void CheckPublisher()
    {
        if (SchedulerAccess.Current != null) throw new SchedulerAccessDeniedException();
    }

    /// <inheritdoc/>
    public Task<EventDelivery> PublishReliableEventAsync(string eventKey, Guid eventId, object payload, CancellationToken ct = default)
    {
        CheckPublisher();
        TriggerCalculator.ValidateKey(eventKey, "EventKey");
        var json = SerializePayload(payload);
        if (eventId == Guid.Empty || json == null || json.Length > 16384)
            throw new SchedulerValidationException("请提供事件 ID，参数不超过 16384 字符。");
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        return SendAsync<EventDelivery>(async s =>
        {
            var item = await s.DeliveryStore.ReadEventAsync(eventId, s._stop);
            if (item != null)
            {
                if (item.Receipt.Digest != digest || item.Receipt.EventKey != eventKey)
                    throw new SchedulerValidationException("同一事件 ID 的主题或内容不一致。");
                return item.Receipt;
            }
            if (s._configKeys == null) throw new SchedulerValidationException("可靠事件需要数据保护服务。");
            var targets = s.MatchingRules(TriggerKind.Event, eventKey, s.Now).Take(65)
                .Select(t => new EventTarget(t.Id, t.Generation, t.JobId, s._jobs[t.JobId].Definition.Group)).ToImmutableArray();
            if (targets.Length > 64) throw new SchedulerValidationException("每条可靠事件最多支持 64 个订阅目标。");
            if (s._store is MemorySchedulerStore memory && memory.EventCount >= s._options.MemoryEventLimit)
                throw s.Refused("event_limit");
            var receipt = new EventDelivery(eventId, eventKey, digest, s.Now, targets, 0, s.Now);
            var encrypted = s._configKeys.CreateProtector("events", eventId.ToString("N")).Protect(json);
            return await s.DeliverEventAsync(new(receipt, 0, encrypted));
        }, ct);
    }

    /// <inheritdoc/>
    public Task<EventDelivery?> GetEventDeliveryAsync(Guid eventId, CancellationToken ct = default)
    {
        CheckPublisher();
        return SendAsync<EventDelivery?>(async s => (await s.DeliveryStore.ReadEventAsync(eventId, s._stop))?.Receipt, ct);
    }

    // 每轮只处理一条事件。定时器指向索引中最早的下次重投时间，空闲时没有后台扫描。
    private async Task ResumeDeliveryAsync(bool start)
    {
        if (_store is not IEventDeliveryStore store) return;
        var first = await store.ReadEventAsync(null, _stop);
        if (!start && first?.Receipt.NextAttemptUtc <= Now && first != null)
        {
            await DeliverEventAsync(first);
            first = await store.ReadEventAsync(null, _stop);
        }
        _eventWake = first?.Receipt.NextAttemptUtc;
    }

    private async Task<EventDelivery> DeliverEventAsync(EventEnvelope item)
    {
        var previous = item.Receipt;
        var targets = previous.Targets.ToBuilder();
        string? json = null;
        try { json = _configKeys!.CreateProtector("events", previous.Id.ToString("N")).Unprotect(item.ProtectedPayload!); }
        catch (CryptographicException) { /* 无法确认正文时转人工，禁止损坏的输入拖垮宿主。 */ }
        var created = new List<ExecutionRecord>();
        var rules = new List<TriggerRecord>();
        var attempts = previous.Attempts + 1;
        var retry = false;
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target.State != "Pending") continue;
            if (json == null || !_triggers.TryGetValue(target.TriggerId, out var t) || t.Generation != target.Generation ||
                t.JobId != target.JobId || t.Definition.Kind != TriggerKind.Event || t.Definition.EventKey != previous.EventKey ||
                !Eligible(t) || !CanFire(t, Now) || _jobs[t.JobId].Definition.Group != target.Group)
            {
                targets[i] = target with { State = "Review", Reason = json == null ? "payload_unavailable" : "subscription_changed" };
                continue;
            }
            var job = _jobs[t.JobId];
            // 事件参数绝不能成为 HTTP URL、凭据或目标配置。
            if (job.Definition.HandlerKey == "http")
            {
                targets[i] = target with { State = "Review", Reason = "http_template_required" };
                continue;
            }
            var reason = AdmissionIssue(job, created.Count) ??
                (SkipBusy(job, created.Count(x => x.JobId == job.Id)) ? "busy" : null);
            if (reason != null)
            {
                retry |= attempts < 8;
                targets[i] = target with { State = attempts < 8 ? "Pending" : "Review", Reason = reason };
                continue;
            }
            job = job with { Definition = job.Definition with { PayloadJson = json } };
            var row = NewExecution(job, t.Id, $"delivery:{t.Id:N}:{previous.Id:N}:{previous.CreatedAtUtc.UtcTicks}", previous.CreatedAtUtc, reserved: created.Count);
            created.Add(row);
            if (t.Definition.MaxFires > 0) rules.Add(CountFire(t, 1));
            targets[i] = target with { State = "Accepted", ExecutionId = row.Id, Reason = null };
        }
        var receipt = previous with { Targets = targets.ToImmutable(), Attempts = attempts,
            NextAttemptUtc = retry ? Now.AddSeconds(1 << attempts) : null };
        await CommitAsync(new(Triggers: rules.Count == 0 ? null : rules, Executions: created)
            { Delivery = new(receipt, item.Version + 1, retry ? item.ProtectedPayload : null)
                { SettledAtUtc = receipt.Targets.All(x => x.State == "Accepted") ? Now : null } });
        if (receipt.NextAttemptUtc is { } next && (_eventWake == null || next < _eventWake)) _eventWake = next;
        foreach (var id in created.Select(x => x.JobId).Distinct()) await RequestReplacementAsync(id);
        return receipt;
    }
}

/// <summary>仅在开发内存存储中保留进程内回执。由引擎预算限制总量。</summary>
public sealed partial class MemorySchedulerStore : IEventDeliveryStore
{
    private readonly Dictionary<Guid, EventEnvelope> _events = [];
    private readonly SortedSet<(DateTimeOffset Due, Guid Id)> _eventIndex = [];
    internal int EventCount => _events.Count;

    /// <inheritdoc/>
    Task<EventEnvelope?> IEventDeliveryStore.ReadEventAsync(Guid? id, CancellationToken ct)
    {
        lock (_gate)
            return Task.FromResult(_events.GetValueOrDefault(id ?? _eventIndex.Min.Id));
    }

    private void SaveEvent(EventEnvelope item)
    {
        var id = item.Receipt.Id;
        if (_events.TryGetValue(id, out var prior) && prior.Receipt.NextAttemptUtc is { } old) _eventIndex.Remove((old, id));
        _events[id] = item;
        if (item.Receipt.NextAttemptUtc is { } next) _eventIndex.Add((next, id));
    }
}
