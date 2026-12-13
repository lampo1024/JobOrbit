using System.Net;
using System.Text.Json;
using EventScheduler.AdminApi;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EventScheduler.Tests;

/// <summary>通过真实宿主的授权过滤器和通知流，验证引擎提交、运行日志与管理面板之间的联动。</summary>
public sealed partial class ConfigurationAndDashboardTests
{
    /// <summary>按三种粒度核对可见任务的执行数，避免切换维度泄露其他组的数据。</summary>
    /// <returns>宿主接口测试任务。</returns>
    [Fact]
    public async Task ExecutionVolumesRespectScopeAndIncludeEmptyBuckets()
    {
        await using var app = await Start(true);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        client.DefaultRequestHeaders.Add("X-Test-Group", "east");
        foreach (var group in new[] { "east", "west" })
        {
            var job = await engine.RegisterAsync(new(group, "noop", Group: group));
            await engine.TriggerNowAsync(job.Id);
        }
        const string url = "/ops/scheduler/api/executions/volume?timeZoneId=";
        using var invalid = await client.GetAsync(url + "unknown-zone");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var json = JsonDocument.Parse(await client.GetStringAsync(url + "Asia%2FShanghai"));
        foreach (var (dimension, count) in new[] { ("minute", 60), ("hour", 24), ("day", 30) })
        {
            var buckets = json.RootElement.GetProperty(dimension).EnumerateArray().ToArray();
            Assert.Equal(count, buckets.Length);
            Assert.Equal(1, buckets.Sum(b => b.GetProperty("count").GetInt32()));
            var starts = buckets.Select(b => b.GetProperty("start").GetInt64()).ToArray();
            Assert.Equal(starts.Order().Distinct(), starts);
        }
    }

    private const string ChangesPath = "/ops/scheduler/api/changes";

    /// <summary>读取一个完整 SSE 事件，忽略协议级重试提示和空闲心跳。</summary>
    /// <param name="reader">当前连接。</param><param name="ct">测试超时。</param>
    /// <returns>事件名称和 JSON 数据。</returns>
    private static async Task<(string Event, string Data)> ReadEventAsync(StreamReader reader, CancellationToken ct)
    {
        string? name = null, data = null;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("event: ")) name = line[7..];
            if (line.StartsWith("data: ")) data = line[6..];
            if (line.Length == 0 && name != null && data != null) return (name, data);
        }
        throw new EndOfStreamException();
    }

    /// <summary>匿名连接不能读取通知，只读面板允许订阅且不泄露非授权分组或执行数据。</summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ChangesRespectDashboardAccessAndGroupScope()
    {
        await using var app = await Start(true);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = app.GetTestClient();
        using var denied = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        client.DefaultRequestHeaders.Add("X-Test-Group", "east");
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("ready", (await ReadEventAsync(stream, timeout.Token)).Event);
        var hidden = await engine.RegisterAsync(new("hidden", "noop", Group: "west"));
        await engine.TriggerNowAsync(hidden.Id);
        await engine.RegisterAsync(new("visible", "noop", Group: "east", PayloadJson: "{\"secret\":\"private\"}"));
        var (name, data) = await ReadEventAsync(stream, timeout.Token);
        Assert.Equal("change", name);
        using var json = JsonDocument.Parse(data);
        var job = Assert.Single(json.RootElement.GetProperty("jobs").EnumerateArray());
        Assert.Equal("visible", job.GetProperty("definition").GetProperty("key").GetString());
        Assert.DoesNotContain("hidden", data);
        Assert.DoesNotContain("private", data);
        Assert.Empty(json.RootElement.GetProperty("executions").EnumerateArray());
        Assert.Empty(json.RootElement.GetProperty("audit").EnumerateArray());
    }

    /// <summary>推送可用于直接更新终态和运行报告，重连后不会发送原始配置。</summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ChangesCarryExecutionRowsAndMaskedReports()
    {
        await using var app = await Start(false);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var job = await engine.RegisterAsync(new("private-job", "noop", PayloadJson: "{\"password\":\"sensitive-value\"}"));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        for (var round = 0; round < 2; round++)
        {
            using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
            Assert.Equal("ready", (await ReadEventAsync(stream, timeout.Token)).Event);
            var id = await engine.TriggerNowAsync(job.Id);
            while (true)
            {
                var (name, data) = await ReadEventAsync(stream, timeout.Token);
                Assert.Equal("change", name);
                Assert.DoesNotContain("sensitive-value", data);
                using var json = JsonDocument.Parse(data);
                var rows = json.RootElement.GetProperty("executions");
                if (rows.GetArrayLength() == 0) continue;
                var row = Assert.Single(rows.EnumerateArray()).GetProperty("row");
                Assert.Equal(id, row.GetProperty("id").GetGuid());
                if (!row.GetProperty("isTerminal").GetBoolean()) continue;
                var attempt = Assert.Single(row.GetProperty("attempts").EnumerateArray());
                Assert.NotEmpty(attempt.GetProperty("report").GetProperty("logs").EnumerateArray());
                break;
            }
        }
    }

    /// <summary>分页基线与事件流关联，只向当前窗口插入匹配的执行，忽略不符合筛选条件的行。</summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ChangesApplyToTheSelectedExecutionWindow()
    {
        await using var app = await Start(false);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var job = await engine.RegisterAsync(new("only-this", "noop"));
        var other = await engine.RegisterAsync(new("other", "noop"));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        using var ready = JsonDocument.Parse((await ReadEventAsync(stream, timeout.Token)).Data);
        client.DefaultRequestHeaders.Add("X-Scheduler-Stream", ready.RootElement.GetProperty("streamId").GetString());
        using var baseline = await client.GetAsync("/ops/scheduler/api/executions/page?search=only-this&pageSize=1&page=1", timeout.Token);
        var window = baseline.Headers.GetValues("X-Scheduler-Window").Single();
        await engine.TriggerNowAsync(other.Id);
        var first = await engine.TriggerNowAsync(job.Id);
        var second = await engine.TriggerNowAsync(job.Id);
        while (true)
        {
            using var batch = JsonDocument.Parse((await ReadEventAsync(stream, timeout.Token)).Data);
            var history = batch.RootElement.GetProperty("history");
            if (history.ValueKind == JsonValueKind.Null || history.GetProperty("total").GetInt32() < 2) continue;
            Assert.Equal(window, history.GetProperty("windowId").GetString());
            Assert.Equal(2, history.GetProperty("total").GetInt32());
            Assert.Equal(second, Assert.Single(history.GetProperty("ids").EnumerateArray()).GetGuid());
            Assert.Empty(history.GetProperty("fill").EnumerateArray());
            break;
        }
        using var next = await client.GetAsync("/ops/scheduler/api/executions/page?search=only-this&pageSize=1&page=2", timeout.Token);
        await engine.TriggerNowAsync(job.Id);
        while (true)
        {
            using var batch = JsonDocument.Parse((await ReadEventAsync(stream, timeout.Token)).Data);
            var history = batch.RootElement.GetProperty("history");
            if (history.ValueKind == JsonValueKind.Null) continue;
            Assert.Equal(2, history.GetProperty("page").GetInt32());
            Assert.Equal(second, Assert.Single(history.GetProperty("fill").EnumerateArray()).GetProperty("id").GetGuid());
            Assert.NotEqual(first, second);
            break;
        }
    }

    /// <summary>长连接建立后撤销账号，后续变更不能继续发送给原订阅者。</summary>
    /// <returns>异步测试任务。</returns>
    [Fact]
    public async Task ChangesStopWhenHostRevokesAccess()
    {
        var access = new LiveAccess();
        await using var app = await Start(false, configure: services => services.AddSingleton<ISchedulerAccessProvider>(access));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("ready", (await ReadEventAsync(stream, timeout.Token)).Event);
        access.Revoked = true;
        await app.Services.GetRequiredService<SchedulerEngine>().RegisterAsync(new("revoked", "noop"));
        Assert.Equal(("revoked", "{}"), await ReadEventAsync(stream, timeout.Token));
        Assert.Null(await stream.ReadLineAsync(timeout.Token));
    }

    /// <summary>模拟宿主在 SSE 连接存续期间撤销当前账号的访问授权。</summary>
    private sealed class LiveAccess : ISchedulerAccessProvider
    {
        public volatile bool Revoked;

        /// <summary>每次鉴权均返回当前状态，不缓存初始授权。</summary>
        /// <param name="context">当前管理请求。</param><returns>有效账号或空。</returns>
        public ValueTask<SchedulerAccess?> GetAsync(HttpContext context) =>
            ValueTask.FromResult<SchedulerAccess?>(Revoked ? null : new("test", ["*"], ["view"]));
    }
}
