namespace JobOrbit;

/// <summary>分组维护时提交用户看到的任务版本，避免覆盖并发编辑。</summary>
public sealed record GroupMember(Guid Id, long Version);

/// <summary>分组命令由调度线程校验。重命名需提供原组完整成员，移动只需选中的成员。</summary>
public sealed record GroupCommand(string Action, long Version, string Name, string? Destination = null, GroupMember[]? Members = null);

/// <summary>前端将目录与已授权的实时任务集合合并，保留手工建立的空分组。</summary>
public sealed record GroupDirectory(long Version, string[] Names, string[] Managed);

/// <summary>分组操作复用任务校验和配置历史，一次事务保存目录及所有成员。</summary>
public sealed partial class SchedulerEngine
{
    private ConsoleState _console = ConsoleState.Empty;

    private GroupDirectory DirectoryFor(SchedulerAccess? access)
    {
        bool Allowed(string group) => access?.Contains(group) != false;
        return new(_console.GroupVersion, _console.Groups.Where(Allowed).ToArray(),
            _options.WorkerGroups.Keys.Where(Allowed).ToArray());
    }

    /// <summary>查询当前账号可见的手工分组和宿主配额分组。</summary>
    /// <param name="ct">取消等待令牌。</param><returns>供界面合并的目录。</returns>
    public Task<GroupDirectory> GroupsAsync(CancellationToken ct = default) =>
        SendAsync<GroupDirectory>(s => ValueTask.FromResult(s.DirectoryFor(SchedulerAccess.Current)), ct);

    /// <summary>创建空组、重命名、移除空组或迁移成员。已受理的执行仍保留旧快照。</summary>
    /// <param name="command">版本、源组、目标组及成员列表。</param><param name="ct">取消等待令牌。</param>
    /// <returns>提交后的目录版本。</returns>
    public Task<long> ChangeGroupAsync(GroupCommand command, CancellationToken ct = default) =>
        SendAsync<long>(async s =>
        {
            if (s._store is not IConsoleStore) throw new SchedulerValidationException("存储未实现分组目录。");
            if (command.Version != s._console.GroupVersion) throw new SchedulerValidationException("分组已更新，请刷新后重试。");
            if (command.Action is not ("create" or "remove" or "rename" or "move"))
                throw new SchedulerValidationException("无法识别分组操作。");
            var name = command.Name;
            var target = command.Action is "move" or "rename" ? command.Destination : name;
            foreach (var value in new[] { name, target })
            {
                if (string.IsNullOrWhiteSpace(value) || value.Length > 100 || value != value.Trim() || value == "*" || value.Any(char.IsControl))
                    throw new SchedulerValidationException("分组名应为 1 至 100 个字符，不能含首尾空格、控制字符或通配符组名。");
                CheckGroup(value);
            }
            var names = s._console.Groups.ToHashSet(StringComparer.Ordinal);
            var jobs = s._jobs.Values.Where(j => j.Status != JobStatus.Deleted).ToArray();
            bool Exists(string group) => names.Contains(group) || s._options.WorkerGroups.ContainsKey(group)
                || jobs.Any(j => j.Definition.Group == group);
            if (command.Action == "create" ? Exists(name) : !Exists(name))
                throw new SchedulerValidationException("分组已存在或来源分组已变更。");
            if (command.Action is "remove" or "rename" && s._options.WorkerGroups.ContainsKey(name))
                throw new SchedulerValidationException("该组绑定宿主并发配额，请先调整宿主配置。");
            if (command.Action is "move" or "rename" && (name == target || Exists(target!) != (command.Action == "move")))
                throw new SchedulerValidationException("请检查目标分组，重命名需使用新名称，移入需选择已有的其他组。");
            var members = jobs.Where(j => j.Definition.Group == name).ToDictionary(j => j.Id);
            var changes = new List<JobRecord>();
            if (command.Action is "move" or "rename")
            {
                var selected = command.Members ?? [];
                if (selected.Any(m => m == null) || selected.DistinctBy(m => m.Id).Count() != selected.Length ||
                    (command.Action == "move" ? selected.Length is < 1 or > 100 : selected.Length != members.Count))
                    throw new SchedulerValidationException("请核对分组成员，单次可移动 1 至 100 个任务。");
                foreach (var member in selected)
                {
                    if (!members.TryGetValue(member.Id, out var job) || job.Version != member.Version)
                        throw new SchedulerValidationException("成员已变更，请重新选择。");
                    var definition = RequireTemplate(job).Definition with { Group = target! };
                    s.ValidateJob(definition);
                    changes.Add(job with { Definition = definition, Version = job.Version + 1, UpdatedAtUtc = s.Now });
                }
                names.Add(target!);
            }
            if (command.Action == "remove" && members.Count != 0) throw new SchedulerValidationException("请先移出全部成员。");
            if (command.Action is "remove" or "rename") names.Remove(name);
            else names.Add(name);
            var state = s._console with { GroupVersion = command.Version + 1, Groups = [.. names.Order(StringComparer.Ordinal)] };
            await s.CommitAsync(new StoreChange(Jobs: changes) { Console = state });
            return state.GroupVersion;
        }, ct);
}
