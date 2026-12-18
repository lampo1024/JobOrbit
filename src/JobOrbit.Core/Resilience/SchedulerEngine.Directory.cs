using System.Collections.Immutable;

namespace JobOrbit;

/// <summary>管理目录的固定大小窗口，只按上页最后一个可见 ID 继续，不向其他分组泄露游标。</summary>
internal sealed record DirectoryPage<T>(T[] Items, Guid? Next);

/// <summary>目录只给新增标识建立排序索引。高频的触发器游标更新直接复用原记录字典。</summary>
public sealed partial class SchedulerEngine
{
    private readonly ImmutableSortedSet<Guid>.Builder _jobIds = ImmutableSortedSet.CreateBuilder<Guid>();
    private readonly ImmutableSortedSet<Guid>.Builder _ruleIds = ImmutableSortedSet.CreateBuilder<Guid>();

    /// <summary>分页读取任务目录，限定每次占用调度线程的工作量。</summary>
    /// <param name="after">上页游标。</param><param name="ct">取消令牌。</param><returns>当前页。</returns>
    internal Task<DirectoryPage<JobRecord>> JobDirectoryAsync(Guid? after, CancellationToken ct) =>
        DirectoryAsync(_jobIds, _jobs, after, Visible, ct);

    /// <summary>分页读取规则目录，沿用当前任务的授权范围。</summary>
    /// <param name="after">上页游标。</param><param name="ct">取消令牌。</param><returns>当前页。</returns>
    internal Task<DirectoryPage<TriggerRecord>> TriggerDirectoryAsync(Guid? after, CancellationToken ct) =>
        DirectoryAsync(_ruleIds, _triggers, after, t => Visible(_jobs[t.JobId]), ct);

    private async Task<DirectoryPage<T>> DirectoryAsync<T>(ImmutableSortedSet<Guid>.Builder index, Dictionary<Guid,T> map,
        Guid? after, Func<T, bool> visible, CancellationToken ct)
    {
        const int size = 200;
        var cursor = after;
        var rows = new List<T>(size);
        Guid? last = null;
        while (true)
        {
            // 即使授权范围极小也每扫描 256 项归还执行权，所有查表均在单写者线程内完成。
            var done = await SendAsync(_ =>
            {
                var ids = index.ToImmutable();
                var i = cursor.HasValue ? ids.IndexOf(cursor.Value) : -1;
                i = i < 0 ? ~i : i + 1;
                var end = Math.Min(i + 256, ids.Count);
                for (; i < end; i++)
                {
                    var id = ids[i];
                    cursor = id;
                    if (!visible(map[id])) continue;
                    rows.Add(map[id]);
                    last = id;
                    if (rows.Count == size) return ValueTask.FromResult(i + 1 == ids.Count);
                }
                return ValueTask.FromResult(i == ids.Count);
            }, ct);
            if (done || rows.Count == size) return new(rows.ToArray(), done ? null : last);
        }
    }

    /// <summary>配置编辑直接读取目标，避免为了一个表单扫描完整目录。</summary>
    /// <param name="id">任务标识。</param><param name="ct">取消令牌。</param><returns>已授权的任务。</returns>
    internal Task<JobRecord> ReadJobAsync(Guid id, CancellationToken ct) =>
        SendAsync(s => ValueTask.FromResult(s.GetJob(id)), ct);
}
