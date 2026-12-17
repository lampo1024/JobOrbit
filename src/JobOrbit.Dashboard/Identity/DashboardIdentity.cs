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
    /// <summary>本地账号文件只保存哈希和安装标志，避免在重启时重新接受初始口令。</summary>
    private sealed record Account(string Username, string Hash, bool Installed);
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
    internal string PrivateDirectory => Path.GetDirectoryName(_file)!;

    /// <summary>读取已保存账号，首次使用只从配置加载初始凭据。文件异常时拒绝回退到旧密码。</summary>
    /// <param name="config">宿主 JobOrbit:Authentication 节。</param><param name="env">用于区分宿主的应用标识。</param>
    /// <param name="path">面板的 Cookie 范围。</param>
    internal DashboardIdentity(IConfiguration config, IHostEnvironment env, string path)
    {
        _path = path;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(env.ApplicationName + "|" + env.EnvironmentName + "|" + path)))[..16];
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
        Setup = new(_account.Installed || config.GetValue("AutoInitialize", false), MarkInstalled);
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
            if (!_account.Installed) Save(_account with { Installed = true }, true);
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
