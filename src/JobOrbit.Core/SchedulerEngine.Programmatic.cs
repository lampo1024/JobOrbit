using System.Text.Json;

namespace JobOrbit;

/// <summary>将宿主代码声明映射到已有任务与触发器模型，持久化处理器标识，避免保存 CLR 类型或委托。</summary>
public sealed partial class SchedulerEngine
{
    /// <inheritdoc cref="IScheduler.ScheduleAsync{TJob}"/>
    public Task<JobRecord> ScheduleAsync<TJob>(string jobKey, TriggerDefinition trigger, object? payload = null,
        string? name = null, string group = "default", CancellationToken ct = default) where TJob : class, IScheduledJob
    {
        var json = SerializePayload(payload);
        return SendAsync<JobRecord>(s =>
        {
            if (SchedulerAccess.Current is { } access && !access.Allows("edit")) throw new SchedulerAccessDeniedException();
            TriggerCalculator.ValidateKey(jobKey, "JobKey");
            var handler = s._registry.HandlerKey(typeof(TJob));
            var normalized = s._calculator.Validate(trigger);
            if (!s._jobKeys.TryGetValue(jobKey, out var id))
                return s.CreateJobAsync(new(jobKey, handler, name, group, json), normalized, null);

            // 重启或并发初始化时只复用相同计划。不能让重复声明重新启用暂停的规则或重放一次性任务。
            var job = s.ExistingJob(id);
            if (job.Definition.HandlerKey == handler && job.Definition.PayloadJson == json &&
                s._triggersByJob.TryGetValue(id, out var ids) && ids.Select(key => s._triggers[key]).Any(t =>
                    t.Status != TriggerStatus.Deleted && SameRule(t.Definition, normalized)))
                return ValueTask.FromResult(job);
            throw new SchedulerValidationException("同名任务的处理器、参数或计划不同，请显式更新已有任务或使用其他任务标识。");
        }, ct);
    }

    // 用户对象的属性访问器和 JSON 转换器可能抛异常，须在进入调度邮箱前完成序列化。
    private static string? SerializePayload(object? payload)
        => payload == null ? null : JsonSerializer.Serialize(payload, JsonSerializerOptions.Web);

    // 日历中的日期数组在反序列化后引用不同，结构相同的规则仍应视为同一计划。
    private static bool SameRule(TriggerDefinition left, TriggerDefinition right)
        => left == right || JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);
}
