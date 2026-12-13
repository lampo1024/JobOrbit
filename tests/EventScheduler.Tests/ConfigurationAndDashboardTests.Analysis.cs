using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace EventScheduler.Tests;

/// <summary>用独立的内存宿主验证概览统计和原执行历史共用的权限、排序及筛选边界。</summary>
public sealed partial class ConfigurationAndDashboardTests
{
    /// <summary>首尝试与重试相隔一小时，实际占用只累计两次工作，不含退避。旧记录不能从错误文本猜测 HTTP 分类。</summary>
    /// <returns>跨分组统计、明细和非法查询断言。</returns>
    [Fact]
    public async Task RankingsAndFilteredPagesShareWindowAndPermissions()
    {
        await using var app = await Start(true);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var store = app.Services.GetRequiredService<ISchedulerStore>();
        var east = await engine.RegisterAsync(new("visible", "noop", Group: "east"));
        var west = await engine.RegisterAsync(new("other", "noop", Group: "west"));
        var end = DateTimeOffset.UtcNow.AddMinutes(-1);
        ExecutionRecord Row(JobRecord job, DateTimeOffset time, string? kind, int retry)
        {
            var id = Guid.NewGuid();
            var first = time.AddHours(-1);
            var last = time.AddMilliseconds(-retry);
            return new(id, job.Id, null, 1, id.ToString(), job.Definition, first, first, ExecutionStatus.DeadLetter,
                2, last, time, Attempts: [
                    new(1, first, first.AddMilliseconds(100), AttemptOutcome.Failed, null),
                    new(2, last, time, AttemptOutcome.Failed, "HTTP 500 secret text")
                        { FailureKind = kind, HttpStatusCode = kind == "http5xx" ? 503 : null }
                ]);
        }
        var slow = Row(east, end.AddMinutes(-2), "http5xx", 300);
        await store.CommitAsync(new(Executions: [slow, Row(east, end, null, 50),
            Row(west, end, "handler", 900), Row(east, end.AddDays(-1), "validation", 999)]), CancellationToken.None);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        client.DefaultRequestHeaders.Add("X-Test-Group", "east");
        const string root = "/ops/scheduler/api/executions/";
        var raw = await client.GetStringAsync(root + "analysis");
        Assert.DoesNotContain("secret text", raw);
        using var data = JsonDocument.Parse(raw);
        var costs = Assert.Single(data.RootElement.GetProperty("costs").EnumerateArray());
        Assert.Equal(550, costs.GetProperty("totalMs").GetInt64());
        Assert.Equal(350, costs.GetProperty("retryMs").GetInt64());
        Assert.Equal(400, costs.GetProperty("p95Ms").GetInt64());
        Assert.Equal(2, costs.GetProperty("count").GetInt32());
        Assert.Equal(new[] { "http5xx", "unknown" }, data.RootElement.GetProperty("failures").EnumerateArray()
            .Select(x => x.GetProperty("cause").GetString()).Order().ToArray());
        var url = root + "page?compact=true&pageSize=1&asOfUtc=" +
            Uri.EscapeDataString(data.RootElement.GetProperty("asOfUtc").GetString()!) + "&analysis=";
        using var failures = JsonDocument.Parse(await client.GetStringAsync(url + "reasons&cause=http5xx&view=failures"));
        Assert.Equal(1, failures.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(slow.Id, failures.RootElement.GetProperty("items")[0].GetProperty("id").GetGuid());
        using var page = JsonDocument.Parse(await client.GetStringAsync(url + "cost&jobId=" + east.Id));
        Assert.Equal(2, page.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(400, page.RootElement.GetProperty("items")[0].GetProperty("workMs").GetInt32());
        using var denied = JsonDocument.Parse(await client.GetStringAsync(url + "cost&jobId=" + west.Id));
        Assert.Equal(0, denied.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(url + "reasons&cause=bad")).StatusCode);
    }

    /// <summary>并发首屏只允许一次冷读。核对跨自然日阈值、权限隔离、创建增量、慢执行明细与清理失效。</summary>
    /// <returns>缓存与下钻的端到端测试任务。</returns>
    [Fact]
    public async Task OverviewCoalescesReadsAndTracksSlowExecutionsAcrossDays()
    {
        await using var app = await Start(true);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var store = app.Services.GetRequiredService<ISchedulerStore>();
        var job = await engine.RegisterAsync(new("long-running", "noop", Group:"east"));
        var now = DateTimeOffset.UtcNow.AddMinutes(-1);
        int[] values = [50000, 30000, 100000, 500, 80000];
        foreach (var (ms, index) in values.Select((ms, i) => (ms, i)))
        {
            var end = now.AddDays(-index);
            var start = end.AddMilliseconds(-ms);
            var id = Guid.NewGuid();
            var row = new ExecutionRecord(id, job.Id, null, 1, id.ToString(), job.Definition, start, start,
                ExecutionStatus.Succeeded, 1, start, end, Attempts: [new(1, start, end, AttemptOutcome.Succeeded, null)]);
            await store.CommitAsync(new(Executions: [row]), CancellationToken.None);
        }
        const string root = "/ops/scheduler/api/executions/";
        const string url = root + "overview?timeZoneId=Asia%2FShanghai";
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        client.DefaultRequestHeaders.Add("X-Test-Group", "east");
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => client.GetAsync(url)));
        Assert.Single(responses, r => r.Headers.GetValues("X-Overview-Cache").Single() == "miss");
        using var json = JsonDocument.Parse(await responses[0].Content.ReadAsStringAsync());
        foreach (var response in responses) response.Dispose();
        var analysis = json.RootElement.GetProperty("analysis");
        var slow = analysis.GetProperty("slow");
        var item = Assert.Single(slow.GetProperty("items").EnumerateArray());
        Assert.Equal(5, item.GetProperty("count").GetInt32());
        Assert.Equal(5, item.GetProperty("days").GetInt32());
        Assert.Equal(4, item.GetProperty("hits")[3].GetInt32());
        Assert.Equal(1, analysis.GetProperty("executions").GetInt32());
        var link = root + "page?analysis=slow&jobId=" + job.Id + "&minDurationMs=30000&asOfUtc=" +
            Uri.EscapeDataString(analysis.GetProperty("asOfUtc").GetString()!) + "&analysisFromUtc=" +
            Uri.EscapeDataString(slow.GetProperty("fromUtc").GetString()!);
        using var page = JsonDocument.Parse(await client.GetStringAsync(link));
        Assert.Equal(4, page.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(100000, page.RootElement.GetProperty("items")[0].GetProperty("durationMs").GetInt32());
        var created = await engine.TriggerNowAsync(job.Id);
        using var next = await client.GetAsync(url);
        Assert.Equal("hit", next.Headers.GetValues("X-Overview-Cache").Single());
        using var updated = JsonDocument.Parse(await next.Content.ReadAsStringAsync());
        Assert.Equal(created, updated.RootElement.GetProperty("records")[0].GetProperty("id").GetGuid());
        Assert.Equal(6, updated.RootElement.GetProperty("volume").GetProperty("day").EnumerateArray().Sum(b => b.GetProperty("count").GetInt32()));
        client.DefaultRequestHeaders.Remove("X-Test-Group");
        client.DefaultRequestHeaders.Add("X-Test-Group", "west");
        using var west = JsonDocument.Parse(await client.GetStringAsync(url));
        Assert.Empty(west.RootElement.GetProperty("records").EnumerateArray());
        Assert.Empty(west.RootElement.GetProperty("analysis").GetProperty("slow").GetProperty("items").EnumerateArray());
        await engine.PruneHistoryAsync(1, false);
        client.DefaultRequestHeaders.Remove("X-Test-Group");
        client.DefaultRequestHeaders.Add("X-Test-Group", "east");
        using var rebuilt = await client.GetAsync(url);
        Assert.Equal("miss", rebuilt.Headers.GetValues("X-Overview-Cache").Single());
    }
}
