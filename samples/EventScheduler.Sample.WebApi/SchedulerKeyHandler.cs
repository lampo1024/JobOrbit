using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

// 仅本地示例：浏览器使用 Basic 登录，独立 API 仅接受显式 Header。
// 正式项目使用自己的 Cookie/OIDC 权限策略，并启用 HTTPS。
public sealed class SchedulerKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var secret = configuration["SchedulerAdmin:ApiKey"];
        if (string.IsNullOrWhiteSpace(secret)) return Task.FromResult(AuthenticateResult.NoResult());
        string? supplied = null;
        if (Scheme.Name == "SchedulerBrowser")
        {
            var auth = Request.Headers.Authorization.ToString();
            if (auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var pair = Encoding.UTF8.GetString(Convert.FromBase64String(auth[6..]));
                    if (pair.StartsWith("admin:", StringComparison.Ordinal)) supplied = pair[6..];
                }
                catch (FormatException) { return Task.FromResult(AuthenticateResult.Fail("Invalid Basic credentials.")); }
            }
        }
        else if (Request.Headers.TryGetValue("X-Scheduler-Key", out var key) && key.Count == 1) supplied = key.ToString();
        if (supplied is null) return Task.FromResult(AuthenticateResult.NoResult());
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(secret)), SHA256.HashData(Encoding.UTF8.GetBytes(supplied))))
            return Task.FromResult(AuthenticateResult.Fail("Invalid scheduler credentials."));
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "scheduler-admin"), new Claim(ClaimTypes.NameIdentifier, "scheduler-admin")], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        if (Scheme.Name == "SchedulerBrowser" && !string.IsNullOrWhiteSpace(configuration["SchedulerAdmin:ApiKey"]))
            Response.Headers.WWWAuthenticate = "Basic realm=\"EventScheduler local demo\", charset=\"UTF-8\"";
        return Task.CompletedTask;
    }
}
