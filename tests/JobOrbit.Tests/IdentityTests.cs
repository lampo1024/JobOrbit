using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>在没有宿主认证方案的 WebApplication 内验证首次安装、会话隔离、密码持久化和事件推送。</summary>
public sealed class IdentityTests
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "joborbit-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _password = Guid.NewGuid().ToString("N");

    private async Task<WebApplication> Start(string? mysql = null, bool restart = false)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration["JobOrbit:Scan:Enabled"] = "false";
        builder.Configuration["JobOrbit:Authentication:DataDirectory"] = _directory;
        builder.Configuration["JobOrbit:Dashboard:Path"] = "/ops";
        if (restart) builder.Configuration["JobOrbit:Dashboard:SetupTheme"] = "light";
        if (!restart)
        {
            builder.Configuration["JobOrbit:Authentication:Username"] = "operator";
            builder.Configuration["JobOrbit:Authentication:Password"] = _password;
        }
        if (mysql != null) builder.Configuration["ConnectionStrings:JobOrbit"] = mysql;
        builder.AddJobOrbit();
        var app = builder.Build();
        app.MapJobOrbit();
        await app.StartAsync();
        return app;
    }

    /// <summary>TestServer 默认没有 Cookie 容器，用独立浏览器状态模拟登录前后令牌轮换。</summary>
    private sealed class Browser(HttpClient client)
    {
        private readonly Dictionary<string, string> _cookies = [];
        internal readonly HttpClient Client = client;

        /// <summary>收集服务器的 Cookie 替换和清除指令。</summary>
        /// <param name="response">当前请求响应。</param>
        private void Accept(HttpResponseMessage response)
        {
            if (!response.Headers.TryGetValues("Set-Cookie", out var cookies)) return;
            foreach (var value in cookies)
            {
                var pair = value.Split(';')[0].Split('=', 2);
                _cookies[pair[0]] = pair[1];
            }
            Client.DefaultRequestHeaders.Remove("Cookie");
            Client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", _cookies.Select(p => p.Key + "=" + p.Value)));
        }

        /// <summary>读取首装状态并替换防伪令牌。</summary>
        /// <returns>当前账号对应的登录或初始化阶段。</returns>
        internal async Task<string> State()
        {
            using var response = await Client.GetAsync("/ops/auth/state");
            Accept(response);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            var header = body.GetProperty("headerName").GetString()!;
            Client.DefaultRequestHeaders.Remove(header);
            Client.DefaultRequestHeaders.Add(header, body.GetProperty("token").GetString()!);
            return body.GetProperty("state").GetString()!;
        }

        /// <summary>向内置认证端点提交命令并接收新的 Cookie。</summary>
        /// <param name="action">操作名称。</param><param name="password">口令。</param>
        /// <param name="next">改密时使用的新密码。</param><returns>响应状态码。</returns>
        internal async Task<HttpStatusCode> Post(string action, string password = "", string? next = null)
        {
            using var response = await Client.PostAsJsonAsync("/ops/auth/" + action, new { username = "operator", password, newPassword = next });
            Accept(response);
            return response.StatusCode;
        }
    }

    /// <summary>请求头已收到后才触发初始化，验证同一连接最终收到真实的 ready 状态。</summary>
    /// <returns>检查改密、登出、重启以及首装前禁止管理操作的断言。</returns>
    [Fact]
    public async Task InternalLoginBootstrapsOnceAndRevokesOldCredentials()
    {
        var next = Guid.NewGuid().ToString("N");
        try
        {
            await using (var app = await Start())
            {
                var browser = new Browser(app.GetTestClient());
                var shell = await browser.Client.GetStringAsync("/ops/");
                Assert.Contains("joborbit-auth", shell);
                Assert.Contains("joborbit-setup-theme\" content=\"Dark\"", shell);
                Assert.Equal(HttpStatusCode.Unauthorized, (await browser.Client.GetAsync("/ops/api/jobs")).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await browser.Client.GetAsync("/ops/api/work-log")).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await browser.Client.GetAsync("/ops/auth/progress")).StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, await browser.Post("login", _password));
                Assert.Equal("login", await browser.State());
                Assert.Equal(HttpStatusCode.Unauthorized, await browser.Post("login", "incorrect"));
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("login", _password));
                Assert.Equal("pending", await browser.State());
                var scheduler = app.Services.GetRequiredService<IScheduler>();
                await Assert.ThrowsAsync<SchedulerValidationException>(() => scheduler.GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(2)));
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await browser.Client.GetAsync("/ops/api/jobs")).StatusCode);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var response = await browser.Client.GetAsync("/ops/auth/progress", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                Assert.Equal("text/event-stream", response.Content.Headers.ContentType!.MediaType);
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
                Assert.Equal("event: progress", await reader.ReadLineAsync(timeout.Token));
                Assert.Contains("pending", await reader.ReadLineAsync(timeout.Token));
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("initialize"));
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("initialize"));
                var tail = await reader.ReadToEndAsync(timeout.Token);
                Assert.DoesNotContain("pending", tail);
                Assert.Contains("ready", tail);
                Assert.Contains("100", tail);
                Assert.Equal("ready", await browser.State());
                Assert.Equal(HttpStatusCode.OK, (await browser.Client.GetAsync("/ops/api/jobs")).StatusCode);
                var log = Assert.Single((await browser.Client.GetFromJsonAsync<StartupLogRun[]>("/ops/api/work-log"))!);
                Assert.Equal("ready", log.State);
                Assert.Contains(log.Entries, e => e.Message.Contains("自动扫描已关闭"));
                Assert.DoesNotContain(_password, JsonSerializer.Serialize(log));
                var second = new Browser(app.GetTestClient());
                await second.State();
                Assert.Equal(HttpStatusCode.NoContent, await second.Post("login", _password));
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("password", _password, next));
                Assert.Equal("login", await second.State());
                Assert.Equal("ready", await browser.State());
                Assert.Equal(HttpStatusCode.NoContent, await browser.Post("logout"));
                Assert.Equal("login", await browser.State());
                var content = await File.ReadAllTextAsync(Path.Combine(_directory, "administrator.json"));
                Assert.DoesNotContain(_password, content);
                Assert.DoesNotContain(next, content);
                await app.StopAsync();
            }
            await using var restarted = await Start(restart: true);
            var user = new Browser(restarted.GetTestClient());
            Assert.Contains("joborbit-setup-theme\" content=\"Light\"", await user.Client.GetStringAsync("/ops/"));
            await user.State();
            Assert.Equal(HttpStatusCode.Unauthorized, await user.Post("login", _password));
            Assert.Equal(HttpStatusCode.NoContent, await user.Post("login", next));
            await restarted.Services.GetRequiredService<IScheduler>().GetSnapshotAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("ready", await user.State());
            var history = await user.Client.GetFromJsonAsync<StartupLogRun[]>("/ops/api/work-log");
            Assert.Equal(2, history!.Length);
            Assert.NotEqual(history[0].Id, history[1].Id);
            Assert.All(history, run => Assert.Equal("ready", run.State));
            await restarted.StopAsync();
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }

    /// <summary>连接失败时宿主仍能提供状态页，不向浏览器回传连接字符串或异常详情。</summary>
    /// <returns>验证重试入口、错误隔离及停机取消。</returns>
    [Fact]
    public async Task BrokenStorageLeavesSetupAvailable()
    {
        try
        {
            await using var app = await Start("Server=127.0.0.1;Port=1;Database=private_db;Password=never-return;ConnectionTimeout=1");
            var user = new Browser(app.GetTestClient());
            await user.State();
            await user.Post("login", _password);
            await user.State();
            for (var i = 0; i < 2; i++)
            {
                Assert.Equal(HttpStatusCode.NoContent, await user.Post("initialize"));
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var response = await user.Client.GetAsync("/ops/auth/progress", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
                while (await reader.ReadLineAsync(timeout.Token) is { } line)
                {
                    Assert.DoesNotContain("private_db", line);
                    Assert.DoesNotContain("never-return", line);
                    if (line.Contains("retry")) break;
                }
                Assert.Equal("retry", await user.State());
                var log = app.Services.GetRequiredService<JobOrbitWorkLog>().Current();
                Assert.Equal("retry", log.State);
                Assert.Equal(i + 1, log.Entries.Count(e => e.Level == "Error"));
                Assert.DoesNotContain("private_db", JsonSerializer.Serialize(log));
                Assert.DoesNotContain("never-return", JsonSerializer.Serialize(log));
            }
            await app.StopAsync();
        }
        finally { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }
}
