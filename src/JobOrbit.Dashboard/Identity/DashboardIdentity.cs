using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JobOrbit.AdminApi;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace JobOrbit.Dashboard;

/// <summary>为内置面板和管理 API 提供独立的多用户会话。首装管理员可在调度库尚未建表时登录。</summary>
internal sealed partial class DashboardIdentity : ISchedulerAccessProvider
{
    /// <summary>账号文件保存密码哈希和安装结果。内存模式仅记住选中的标识，不保存业务参数。</summary>
    private sealed record Account(string Username, string Hash, bool Installed, string[]? MemorySamples = null,
        Member[]? Users = null);

    /// <summary>会话保存签发时的权限。用户变更在同一个锁内撤销会话，让长连接下次复核时立即失效。</summary>
    private sealed record Session(Guid UserId, SchedulerAccess Access, string RoleLabel, DateTimeOffset Expires);
    private readonly PasswordHasher<string> _hasher = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly string _file;
    private readonly string _path;
    private readonly string _cookie;
    private readonly TimeSpan _duration;
    private Account _account;
    // 未注册的用户名共享一个限流桶，避免随机账号耗尽内存。不同用户的失败次数互不影响。
    private readonly Dictionary<string, (int Attempts, DateTimeOffset Until)> _failures = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _passwordWork = new(2);

    internal SchedulerInitialization Setup { get; }
    internal InitializationSample[] Samples { get; }
    private readonly bool _memory;
    internal string PrivateDirectory => Path.GetDirectoryName(_file)!;

    /// <summary>读取已保存账号，首次使用只从配置加载初始凭据。文件异常时拒绝回退到旧密码。</summary>
    /// <param name="config">宿主 JobOrbit:Authentication 节。</param><param name="env">用于区分宿主的应用标识。</param>
    /// <param name="path">面板的 Cookie 范围。</param>
    /// <param name="samples">本次部署可用的示例任务目录。</param>
    /// <param name="memory">内存存储重启后没有任务记录，需按安装选择重建示例。</param>
    internal DashboardIdentity(IConfiguration config, IHostEnvironment env, string path,
        InitializationSample[] samples, bool memory)
    {
        Samples = samples;
        _memory = memory;
        _path = path;
        string InstanceKey(string mount) => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(env.ApplicationName + "|" + env.EnvironmentName + "|" + mount)))[..16];
        var key = InstanceKey(path);
        _cookie = "JobOrbit." + key;
        var minutes = config.GetValue("SessionMinutes", 480);
        if (minutes is < 1 or > 10080) throw new InvalidOperationException("JobOrbit 会话有效期应为 1 至 10080 分钟。");
        _duration = TimeSpan.FromMinutes(minutes);
        // 默认使用服务账号私有目录，避免账号文件落入应用的静态资源目录。
        var directory = config["DataDirectory"];
        if (string.IsNullOrWhiteSpace(directory))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(home)) throw new InvalidOperationException("请配置 JobOrbit:Authentication:DataDirectory。");
            directory = Path.Combine(home, "JobOrbit", key);
            // 默认路由更名后仍使用原管理员、首装标记和工作日志。自定义路径和显式账号目录保持隔离。
            if (path == DashboardOptions.DefaultPath && !File.Exists(Path.Combine(directory, "administrator.json")))
            {
                var previous = Path.Combine(home, "JobOrbit", InstanceKey("/scheduler"));
                if (File.Exists(Path.Combine(previous, "administrator.json"))) directory = previous;
            }
        }
        if (!Path.IsPathFullyQualified(directory))
            throw new InvalidOperationException("JobOrbit 账号目录需要使用绝对路径。");
        _file = Path.Combine(directory, "administrator.json");
        if (File.Exists(_file))
        {
            _account = JsonSerializer.Deserialize<Account>(File.ReadAllBytes(_file))
                ?? throw new InvalidOperationException("JobOrbit 账号文件无效。");
            if (string.IsNullOrWhiteSpace(_account.Username) || string.IsNullOrWhiteSpace(_account.Hash))
                throw new InvalidOperationException("JobOrbit 账号记录不完整。");
        }
        else
        {
            var username = config["Username"]?.Trim();
            var password = config["Password"];
            if (string.IsNullOrWhiteSpace(username) || username.Length > 100 || username.Any(char.IsControl) ||
                string.IsNullOrWhiteSpace(password) || password.Length is < 8 or > 256)
                throw new InvalidOperationException("请在 JobOrbit:Authentication 中配置初始 Username 和 8 至 256 位 Password。");
            _account = new(username, _hasher.HashPassword(username, password), false);
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
            else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Save(_account, false);
        }
        ValidateDirectory();
        Setup = new(false, MarkInstalled);
        if (_account.Installed || config.GetValue("AutoInitialize", false))
        {
            // 持久化库只恢复原记录。升级、自动首装或更换存储时均不能默认导入新的示例。
            var keys = _account.Installed && memory ? _account.MemorySamples : null;
            Setup.Start(keys == null ? [] : samples.Where(x => keys.Contains(x.Definition.Key)).ToArray());
        }
    }

    // 同目录原子替换，进程异常退出也不能将半个账号记录或初始口令写入正式文件。
    private void Save(Account account, bool replace)
    {
        var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options))
            {
                JsonSerializer.Serialize(stream, account);
                stream.Flush(true);
            }
            File.Move(temp, _file, replace);
            _account = account;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private void MarkInstalled()
    {
        lock (_gate)
            if (!_account.Installed) Save(_account with
            {
                Installed = true,
                MemorySamples = _memory && Setup.Samples.Count > 0 ? Setup.Samples.Select(x => x.Definition.Key).ToArray() : null
            }, true);
    }

    /// <summary>内存模式只追加真正新建的示例键，保留首装选择及并发改密后的账号。</summary>
    /// <param name="added">调度命令成功提交的任务标识。</param>
    /// <returns>是否无需额外保存或已记录。落盘失败不重试已提交的调度事务。</returns>
    internal bool RememberSamples(string[] added)
    {
        if (!_memory || added.Length == 0) return true;
        lock (_gate)
        {
            var keys = (_account.MemorySamples ?? []).Union(added, StringComparer.Ordinal).ToArray();
            try { Save(_account with { MemorySamples = keys }, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            return true;
        }
    }

    /// <summary>仅接受目录中的标识，提交前在会话锁内复核身份，避免登出或改密后的旧页面启动安装。</summary>
    /// <param name="http">已通过防伪校验的管理员请求。</param>
    /// <param name="keys">显式勾选的任务标识，旧版空请求不创建示例。</param>
    /// <returns>受理结果，或无效选择、并发冲突、会话过期的提示。</returns>
    internal IResult Initialize(HttpContext http, string[]? keys)
    {
        InitializationSample[]? selected = null;
        if (keys != null)
        {
            if (keys.Length > Samples.Length) return Results.BadRequest(new { error = "示例任务数量超出可选范围。" });
            var requested = keys.ToHashSet(StringComparer.Ordinal);
            selected = Samples.Where(x => requested.Contains(x.Definition.Key)).ToArray();
            if (selected.Length != keys.Length)
                return Results.BadRequest(new { error = "示例任务不存在或重复，请刷新后重新选择。" });
        }
        lock (_gate)
        {
            if (Current(http) is not { } actor) return Results.Unauthorized();
            if (actor.UserId != Guid.Empty) return Results.StatusCode(403);
            return Setup.Start(selected) ? Results.NoContent()
                : Results.Conflict(new { error = "其他窗口已开始初始化，请刷新查看实际进度。" });
        }
    }

    private CookieOptions Cookie(HttpContext http) => new()
    {
        Path = http.Request.PathBase.Add(_path).Value, HttpOnly = true, Secure = http.Request.IsHttps,
        IsEssential = true, SameSite = SameSiteMode.Strict, MaxAge = _duration
    };

    /// <summary>每次管理请求和长连接推送都重新验证会话，宿主用户不能升级为面板管理员。</summary>
    /// <param name="context">当前面板请求。</param><returns>当前账号的实际授权，失效时为空。</returns>
    public ValueTask<SchedulerAccess?> GetAsync(HttpContext context) => ValueTask.FromResult(Current(context)?.Access);

    /// <summary>仅为内置面板会话提供角色展示和管理入口，不能用宿主的通配权限推断超级管理员身份。</summary>
    /// <param name="http">面板握手请求。</param><returns>角色名称和是否为初始超级管理员。</returns>
    internal (string? Label, bool IsOwner) Describe(HttpContext http)
    {
        var session = Current(http);
        return (session?.RoleLabel, session?.UserId == Guid.Empty);
    }

    /// <summary>验证服务端会话并生成独立的防伪身份，不沿用宿主登录状态。</summary>
    /// <param name="http">仅限面板路径的请求。</param><returns>管理员账号或空。</returns>
    internal string? Identify(HttpContext http)
    {
        var name = Current(http)?.Access.Actor;
        http.User = name == null ? new ClaimsPrincipal(new ClaimsIdentity()) :
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, name),
                new Claim(ClaimTypes.Name, name)], "JobOrbit"));
        http.Features.Set<ISchedulerAccessProvider>(this);
        return name;
    }

    private Session? Current(HttpContext http)
    {
        lock (_gate)
        {
            var id = http.Request.Cookies[_cookie];
            return id != null && _sessions.TryGetValue(id, out var session) && session.Expires > DateTimeOffset.UtcNow
                ? session : null;
        }
    }

    private void Revoke(Guid userId)
    {
        foreach (var pair in _sessions.Where(p => p.Value.UserId == userId).ToArray()) _sessions.Remove(pair.Key);
    }

    /// <summary>登录或修改本人密码。耗时的密码验证在会话锁外进行，避免阻塞面板推送和普通查询。</summary>
    /// <param name="http">当前请求。</param><param name="username">登录账号，改密时取自已认证身份。</param>
    /// <param name="password">原密码。</param><param name="next">仅在改密时提供新密码。</param>
    /// <returns>固定错误提示或成功响应，不回显凭据。</returns>
    internal IResult Authenticate(HttpContext http, string? username, string? password, string? next = null)
    {
        static IResult Busy() => Results.Json(new { error = "尝试次数过多，请稍后再试。" }, statusCode: 429);
        static IResult Invalid() => Results.Json(new { error = "账号或密码不正确。" }, statusCode: 401);
        if (username is not { Length: >= 1 and <= 100 } || password is not { Length: >= 1 and <= 256 }) return Invalid();
        Member? user;
        string hash;
        string bucket;
        lock (_gate)
        {
            user = FindMember(username.Trim());
            bucket = user?.Username ?? "";
            if (_failures.TryGetValue(bucket, out var failed) && failed.Attempts >= 6 && failed.Until > DateTimeOffset.UtcNow)
                return Busy();
            if (next != null && (user == null || Current(http)?.UserId != user.Id)) return Results.Unauthorized();
            // 对未知账号也做一次等价的校验，且绝不签发会话。
            hash = user?.Hash ?? _account.Hash;
        }
        if (!_passwordWork.Wait(0)) return Busy();
        try
        {
            var valid = _hasher.VerifyHashedPassword(bucket, hash, password) != PasswordVerificationResult.Failed;
            string? replacement = null;
            if (valid && user is { Enabled: true } && next != null)
            {
                if (string.IsNullOrWhiteSpace(next) || next.Length is < 8 or > 256 || next == password)
                    return Results.BadRequest(new { error = "请使用与当前密码不同的 8 至 256 位新密码。" });
                replacement = _hasher.HashPassword(bucket, next);
            }
            lock (_gate)
            {
                var now = DateTimeOffset.UtcNow;
                // 验证期间管理员可能已停用、改密或调岗，禁止依据旧快照发放新会话。
                if (!valid || user is not { Enabled: true } || FindMember(bucket) != user)
                {
                    if (!_failures.TryGetValue(bucket, out var prior) || now >= prior.Until) prior = (0, now.AddMinutes(1));
                    _failures[bucket] = (prior.Attempts + 1, prior.Attempts >= 5 ? now.AddMinutes(1) : prior.Until);
                    return Invalid();
                }
                if (replacement != null)
                {
                    if (Current(http)?.UserId != user.Id) return Results.Unauthorized();
                    if (user.Id == Guid.Empty)
                    {
                        Save(_account with { Hash = replacement }, true);
                        Revoke(user.Id);
                    }
                    else SaveMember(user with { Hash = replacement, Version = user.Version + 1 });
                }
                _failures.Remove(bucket);
                foreach (var pair in _sessions.Where(p => p.Value.Expires <= now).ToArray()) _sessions.Remove(pair.Key);
                _sessions.Remove(http.Request.Cookies[_cookie] ?? "");
                var owned = _sessions.Where(p => p.Value.UserId == user.Id).ToArray();
                if (owned.Length >= 32) _sessions.Remove(owned.MinBy(p => p.Value.Expires).Key);
                var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var role = RoleFor(user);
                _sessions.Add(id, new(user.Id, new(user.Username, ["*"], [.. role.Permissions]), role.Label, now + _duration));
                http.Response.Cookies.Append(_cookie, id, Cookie(http));
                return Results.NoContent();
            }
        }
        finally { _passwordWork.Release(); }
    }

    /// <summary>撤销当前浏览器的登录凭据，已建立的 SSE 将在下次检查时结束。</summary>
    /// <param name="http">当前登出请求。</param><returns>无正文的成功响应。</returns>
    internal IResult SignOut(HttpContext http)
    {
        lock (_gate) _sessions.Remove(http.Request.Cookies[_cookie] ?? "");
        http.Response.Cookies.Delete(_cookie, Cookie(http));
        return Results.NoContent();
    }
}
