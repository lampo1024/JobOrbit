using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace JobOrbit.Dashboard;

/// <summary>在现有首装账号文件中维护内置用户，管理 API 复用调度器的权限检查和操作审计。</summary>
internal sealed partial class DashboardIdentity
{
    // 私有文件面向小规模运维团队，限制文件重写和单次列表响应的最大成本。
    private const int MaxMembers = 200;

    /// <summary>内置角色对接 SchedulerAccess 的显式权限，只有原始管理员拥有通配权限。</summary>
    private sealed record Role(string Key, string Label, string Description, string[] Permissions);
    private static readonly Role Owner = new("owner", "超级管理员", "全部权限，含用户管理和首次初始化。", ["*"]);
    private static readonly Role[] Roles =
    [
        new("viewer", "只读用户", "查看任务、运行状态、执行历史和资源监控。", ["view"]),
        new("operator", "调度操作员", "可执行、取消、重放和补跑任务，处理死信。", ["view", "execute", "replay", "backfill"]),
        new("maintainer", "任务维护员", "可执行和维护任务、触发器及工作流，可导入和导出任务。", ["view", "execute", "replay", "backfill", "edit"]),
        new("auditor", "审计员", "只读查看运行数据、系统配置、审计和维护记录，可导出执行记录。", ["view", "audit", "export"]),
        new("admin", "系统管理员", "管理调度、系统配置和数据维护，含删除及清理权限。", ["view", "execute", "replay", "backfill", "edit", "delete", "audit", "export", "admin"])
    ];

    /// <summary>账号文件中的成员。版本用于拒绝其他窗口中已过期的管理操作。</summary>
    private sealed record Member(Guid Id, string Username, string Hash, string Role, bool Enabled,
        DateTimeOffset? CreatedAtUtc, int Version);

    /// <summary>管理表格只能接收白名单字段，禁止序列化密码哈希。</summary>
    private sealed record UserRow(Guid Id, string Username, string Role, string RoleLabel, bool Enabled,
        DateTimeOffset? CreatedAtUtc, int Version, bool IsOwner);

    /// <summary>新账号只接受账号、初始密码和预置角色，标识与状态由服务端生成。</summary>
    private sealed record CreateUser(string? Username, string? Password, string? Role);
    /// <summary>调整角色或启停时强制携带原版本，不能借此接口修改账号或密码。</summary>
    private sealed record UpdateUser(string? Role, bool? Enabled, int Version);
    /// <summary>密码重置与账户属性分离，防止误提交浏览器自动填充的值。</summary>
    private sealed record ResetPassword(string? Password, int Version);

    /// <summary>仅在内置认证模式下挂载，外层提供防伪校验、只读限制、授权复核和审计。</summary>
    /// <param name="api">受 AdminSecurity 保护的面板管理路由。</param>
    internal void MapUsers(RouteGroupBuilder api)
    {
        api.MapGet("/users", (HttpContext http) => ListUsers(http));
        api.MapPost("/users", (HttpContext http, CreateUser request) => Create(http, request));
        api.MapPut("/users/{id:guid}", (HttpContext http, Guid id, UpdateUser request) => Update(http, id, request));
        api.MapPost("/users/{id:guid}/password", (HttpContext http, Guid id, ResetPassword request) => Reset(http, id, request));
    }

    // 兼容只有根账号的旧文件。保留独立的根账号字段，永远不允许成员列表覆盖它。
    private Member Root => new(Guid.Empty, _account.Username, _account.Hash, Owner.Key, true, null, 0);
    private Member? FindMember(string name) =>
        string.Equals(_account.Username, name, StringComparison.OrdinalIgnoreCase) ? Root :
        _account.Users?.FirstOrDefault(u => string.Equals(u.Username, name, StringComparison.OrdinalIgnoreCase));

    private static Role RoleFor(Member user) => user.Id == Guid.Empty ? Owner : Roles.Single(r => r.Key == user.Role);
    private static UserRow Row(Member user) => new(user.Id, user.Username, user.Role, RoleFor(user).Label,
        user.Enabled, user.CreatedAtUtc, user.Version, user.Id == Guid.Empty);

    // 不接受未知角色、重复账号或保留标识，避免部署时人为改错文件造成权限扩大。
    private void ValidateDirectory()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _account.Username };
        var ids = new HashSet<Guid> { Guid.Empty };
        if (_account.Users is { } users && (users.Length > MaxMembers || users.Any(user =>
            user == null || !ValidName(user.Username) || !names.Add(user.Username) || !ids.Add(user.Id) ||
            string.IsNullOrWhiteSpace(user.Hash) || user.Version < 1 || !Roles.Any(role => role.Key == user.Role))))
            throw new InvalidOperationException("JobOrbit 用户目录无效，请检查账号、标识及角色配置。");
    }

    /// <summary>登录失败时也保留尝试的账号。已知用户统一采用登记名，其他输入仅允许合法账号字符。</summary>
    /// <param name="input">登录请求提交的账号字段。</param><returns>审计使用的账号，空值和异常输入统一记为未识别账号。</returns>
    internal string LoginActor(string? input)
    {
        if (input is not { Length: >= 1 and <= 100 }) return "未识别账号";
        var name = input.Trim();
        lock (_gate) return FindMember(name)?.Username ?? (ValidName(name) ? name : "未识别账号");
    }

    private static bool ValidName(string? name) => name is { Length: >= 1 and <= 64 } &&
        name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or '@');

    private void RequireOwner(HttpContext http)
    {
        if (Current(http)?.UserId != Guid.Empty) throw new SchedulerAccessDeniedException();
    }

    private object ListUsers(HttpContext http)
    {
        lock (_gate)
        {
            RequireOwner(http);
            var result = new
            {
                users = (_account.Users ?? []).Prepend(Root).Select(Row).ToArray(),
                roles = Roles.Prepend(Owner).Select(r => new { r.Key, r.Label, r.Description, assignable = r != Owner }).ToArray(),
                limit = MaxMembers
            };
            RequireOwner(http);
            return result;
        }
    }

    // 只在持锁时提交不可变副本。写盘成功后再撤销旧会话，防止失败后内存与文件不一致。
    private UserRow SaveMember(Member member)
    {
        if (member.Id == Guid.Empty) throw new SchedulerAccessDeniedException();
        var users = (_account.Users ?? []).ToList();
        var index = users.FindIndex(u => u.Id == member.Id);
        if (index < 0) users.Insert(0, member);
        else users[index] = member;
        Save(_account with { Users = users.ToArray() }, true);
        Revoke(member.Id);
        _failures.Remove(member.Username);
        return Row(member);
    }

    private static string ValidateRole(string? key) =>
        Roles.FirstOrDefault(r => r.Key == key)?.Key ?? throw new SchedulerValidationException("请选择有效的用户角色。");

    private string HashPassword(string name, string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length is < 8 or > 256)
            throw new SchedulerValidationException("密码长度应为 8 至 256 位，不能全部为空格。");
        if (!_passwordWork.Wait(0)) throw new SchedulerValidationException("正在处理其他密码请求，请稍后再试。");
        try { return _hasher.HashPassword(name, password); }
        finally { _passwordWork.Release(); }
    }

    private UserRow Create(HttpContext http, CreateUser request)
    {
        RequireOwner(http);
        var name = request.Username?.Trim() ?? "";
        if (!ValidName(name)) throw new SchedulerValidationException("账号限 1 至 64 位，可用中文、字母、数字和 . _ - @。");
        var role = ValidateRole(request.Role);
        var hash = HashPassword(name, request.Password);
        lock (_gate)
        {
            RequireOwner(http);
            if (FindMember(name) != null) throw new SchedulerValidationException("账号已存在，请更换账号。");
            if (_account.Users?.Length >= MaxMembers) throw new SchedulerValidationException("内置用户数量已达上限。");
            return SaveMember(new(Guid.NewGuid(), name, hash, role, true, DateTimeOffset.UtcNow, 1));
        }
    }

    private Member ForChange(HttpContext http, Guid id, int version)
    {
        RequireOwner(http);
        if (id == Guid.Empty) throw new SchedulerAccessDeniedException();
        var user = _account.Users?.FirstOrDefault(u => u.Id == id);
        return user != null && user.Version == version ? user :
            throw new SchedulerValidationException("账号已变更，请刷新用户列表后重试。");
    }

    private UserRow Update(HttpContext http, Guid id, UpdateUser request)
    {
        lock (_gate)
        {
            var user = ForChange(http, id, request.Version);
            var role = ValidateRole(request.Role);
            var enabled = request.Enabled ?? throw new SchedulerValidationException("请选择账号状态。");
            if (user.Role == role && user.Enabled == enabled) return Row(user);
            return SaveMember(user with { Role = role, Enabled = enabled, Version = user.Version + 1 });
        }
    }

    private UserRow Reset(HttpContext http, Guid id, ResetPassword request)
    {
        Member user;
        lock (_gate) user = ForChange(http, id, request.Version);
        var hash = HashPassword(user.Username, request.Password);
        lock (_gate)
        {
            // 计算哈希期间账号可能已被停用或自行改密，重新校验操作者和目标版本。
            user = ForChange(http, id, request.Version);
            return SaveMember(user with { Hash = hash, Version = user.Version + 1 });
        }
    }
}
