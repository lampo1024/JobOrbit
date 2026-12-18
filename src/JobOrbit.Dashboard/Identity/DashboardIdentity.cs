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

/// <summary>独立管理员身份与有期限的内存会话。独立于宿主认证，并可在调度库尚未建表时登录。</summary>
internal sealed class DashboardIdentity : ISchedulerAccessProvider
{
    /// <summary>账号文件保存密码哈希和安装结果。内存模式仅记住选中的标识，不保存业务参数。</summary>
    private sealed record Account(string Username, string Hash, bool Installed, string[]? MemorySamples = null);
    private readonly PasswordHasher<string> _hasher = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _sessions = new(StringComparer.Ordinal);
    private readonly string _file;
    private readonly string _path;
    private readonly string _cookie;
    private readonly TimeSpan _duration;
    private Account _account;
    private int _attempts;
    private DateTimeOffset _blockedUntil;
    private DateTimeOffset _window;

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
            if (Current(http) == null) return Results.Unauthorized();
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
    /// <param name="context">当前面板请求。</param><returns>会话有效时的内部管理员授权，否则为空。</returns>
    public ValueTask<SchedulerAccess?> GetAsync(HttpContext context)
    {
        var name = Current(context);
        return ValueTask.FromResult<SchedulerAccess?>(name == null ? null : new(name, ["*"], ["*"]));
    }

    /// <summary>验证服务端会话并生成独立的防伪身份，不沿用宿主登录状态。</summary>
    /// <param name="http">仅限面板路径的请求。</param><returns>管理员账号或空。</returns>
    internal string? Identify(HttpContext http)
    {
        var name = Current(http);
        http.User = name == null ? new ClaimsPrincipal(new ClaimsIdentity()) :
            new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, name),
                new Claim(ClaimTypes.Name, name)], "JobOrbit"));
        http.Features.Set<ISchedulerAccessProvider>(this);
        return name;
    }

    private string? Current(HttpContext http)
    {
        lock (_gate)
        {
            var id = http.Request.Cookies[_cookie];
            return id != null && _sessions.TryGetValue(id, out var until) && until > DateTimeOffset.UtcNow
                ? _account.Username : null;
        }
    }

    /// <summary>校验旧密码后创建或更换会话。改密立即撤销本进程所有旧会话。</summary>
    /// <param name="http">当前请求。</param><param name="username">登录账号，改密时使用已认证身份。</param>
    /// <param name="password">原密码。</param><param name="next">仅在改密时提供新密码。</param>
    /// <returns>固定错误提示或成功响应，不回显凭据。</returns>
    internal IResult Authenticate(HttpContext http, string? username, string? password, string? next = null)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (now < _blockedUntil)
                return Results.Json(new { error = "尝试次数过多，请稍后再试。" }, statusCode: 429);
            if (now >= _window) { _attempts = 0; _window = now.AddMinutes(1); }
            if (next != null && Current(http) == null) return Results.Unauthorized();
            if (password is not { Length: >= 1 and <= 256 } ||
                _hasher.VerifyHashedPassword(_account.Username, _account.Hash, password) == PasswordVerificationResult.Failed ||
                username != _account.Username)
            {
                if (++_attempts >= 6) _blockedUntil = now.AddMinutes(1);
                return Results.Json(new { error = "账号或密码不正确。" }, statusCode: 401);
            }
            _attempts = 0;
            if (next != null)
            {
                if (string.IsNullOrWhiteSpace(next) || next.Length is < 8 or > 256 || next == password)
                    return Results.BadRequest(new { error = "请使用与当前密码不同的 8 至 256 位新密码。" });
                Save(_account with { Hash = _hasher.HashPassword(username, next) }, true);
                _sessions.Clear();
            }
            foreach (var pair in _sessions.Where(p => p.Value <= now).ToArray()) _sessions.Remove(pair.Key);
            _sessions.Remove(http.Request.Cookies[_cookie] ?? "");
            if (_sessions.Count >= 32) _sessions.Remove(_sessions.MinBy(p => p.Value).Key);
            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            _sessions.Add(id, now + _duration);
            http.Response.Cookies.Append(_cookie, id, Cookie(http));
            return Results.NoContent();
        }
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
