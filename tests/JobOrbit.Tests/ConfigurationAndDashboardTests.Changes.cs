using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using JobOrbit.AdminApi;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace JobOrbit.Tests;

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

    /// <summary>缩容、扩容和恢复默认值都要主动更新已连接的浏览器，扩容不能找回已经淘汰的消息。</summary>
    /// <returns>检查原连接和新连接，覆盖没有新任务时的配置推送。</returns>
    [Fact]
    public async Task LiveExecutionLogResizesOnlineWithoutResurrectingEntries()
    {
        await using var app = await Start(false);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var job = await engine.RegisterAsync(new("compact", "noop"));
        var id = await engine.TriggerNowAsync(job.Id);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while ((await engine.GetExecutionAsync(id, timeout.Token))?.Status != ExecutionStatus.Succeeded)
            await Task.Delay(10, timeout.Token);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        var initial = JsonSerializer.Deserialize<JsonElement>((await ReadEventAsync(stream, timeout.Token)).Data);
        Assert.Equal(3, initial.GetProperty("executionLog").GetProperty("entries").GetArrayLength());
        var settings = await engine.SettingsAsync();
        foreach (var invalid in new[] { 0, 5001 })
            await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.ChangeSettingsAsync(
                new(settings.Version, settings.Effective) { Policy = settings.Policy with { ExecutionLogCapacity = invalid } }));
        foreach (var capacity in new[] { 2, 5, 300 })
        {
            settings = await engine.ChangeSettingsAsync(capacity == 300 ? new(settings.Version, Reset: true) :
                new(settings.Version, settings.Effective) { Policy = settings.Policy with { ExecutionLogCapacity = capacity } });
            var delta = JsonSerializer.Deserialize<JsonElement>((await ReadEventAsync(stream, timeout.Token)).Data);
            var window = delta.GetProperty("executionLog");
            Assert.Equal(capacity, window.GetProperty("capacity").GetInt32());
            Assert.True(window.GetProperty("replace").GetBoolean());
            Assert.Equal(["Running", "Succeeded"], window.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("phase").GetString()));
        }
        using var next = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await next.Content.ReadAsStreamAsync());
        var ready = JsonSerializer.Deserialize<JsonElement>((await ReadEventAsync(reader, timeout.Token)).Data);
        Assert.Equal(2, ready.GetProperty("executionLog").GetProperty("entries").GetArrayLength());
    }

    /// <summary>让第一次尝试停在处理器内，确认管理流在任务完成之前就能看到进度。第二次同步返回。</summary>
    private sealed class RetryProbe : IJobExecutionMiddleware
    {
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>仅阻塞指定任务，其他组的任务用于验证权限隔离。</summary>
        /// <param name="context">待测尝试。</param><param name="next">真正的处理器。</param>
        /// <param name="cancellationToken">宿主停止时取消等待。</param><returns>中间件调用。</returns>
        public async ValueTask InvokeAsync(JobExecutionContext context, JobExecutionDelegate next, CancellationToken cancellationToken)
        {
            if (context.JobKey == "invoice" && context.Attempt == 1)
            {
                await Release.Task.WaitAsync(cancellationToken);
                throw new InvalidOperationException("private-exception");
            }
            await next(context, cancellationToken);
        }
    }

    /// <summary>验证实时尝试不会被列表合并吞掉，且重连基线、分组和耗时与实际执行记录相符。</summary>
    /// <returns>穿过管理端授权和 SSE 序列化的集成测试。</returns>
    [Fact]
    public async Task LiveExecutionLogReportsEachAttemptAndRestoresOnlyVisibleEvents()
    {
        var probe = new RetryProbe();
        await using var app = await Start(true, configure: services => services.AddSingleton<IJobExecutionMiddleware>(probe));
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var hidden = await engine.RegisterAsync(new("hidden", "noop", Group: "west"));
        await engine.TriggerNowAsync(hidden.Id);
        var job = await engine.RegisterAsync(new("invoice", "noop", "开票", "east", "{\"data\":\"secret-input\"}",
            Retry: new(2, 1, 1, 0)));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        client.DefaultRequestHeaders.Add("X-Test-Group", "east");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        var initial = JsonSerializer.Deserialize<JsonElement>((await ReadEventAsync(stream, timeout.Token)).Data);
        Assert.Empty(initial.GetProperty("executionLog").GetProperty("entries").EnumerateArray());
        var id = await engine.TriggerNowAsync(job.Id);
        var events = new List<JsonElement>();
        while (events.Count < 6)
        {
            var frame = JsonSerializer.Deserialize<JsonElement>((await ReadEventAsync(stream, timeout.Token)).Data);
            if (frame.TryGetProperty("executionLog", out var log) && log.ValueKind == JsonValueKind.Object)
                events.AddRange(log.GetProperty("entries").EnumerateArray());
            if (!probe.Release.Task.IsCompleted && events.Count >= 2)
            {
                Assert.Equal(ExecutionStatus.Running, (await engine.GetExecutionAsync(id))!.Status);
                probe.Release.SetResult();
            }
        }
        Assert.Equal(["Started", "Running", "Failed", "Started", "Running", "Succeeded"],
            events.Select(row => row.GetProperty("phase").GetString()));
        Assert.Equal([1, 1, 1, 2, 2, 2], events.Select(row => row.GetProperty("attempt").GetInt32()));
        Assert.True(events[2].GetProperty("willRetry").GetBoolean());
        var attempts = (await engine.GetExecutionAsync(id))!.Attempts;
        foreach (var attempt in attempts)
            Assert.Equal((long)(attempt.FinishedAtUtc - attempt.StartedAtUtc).TotalMilliseconds,
                events[attempt.Number * 3 - 1].GetProperty("durationMs").GetInt64());
        Assert.All(events, row =>
        {
            Assert.Equal("开票", row.GetProperty("jobName").GetString());
            Assert.Equal(id, row.GetProperty("executionId").GetGuid());
            Assert.DoesNotContain("secret-input", row.GetRawText());
            Assert.DoesNotContain("private-exception", row.GetRawText());
        });
        using var next = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await next.Content.ReadAsStreamAsync());
        var ready = JsonSerializer.Deserialize<JsonElement>((await ReadEventAsync(reader, timeout.Token)).Data);
        Assert.Equal(events.Select(x => x.GetRawText()), ready.GetProperty("executionLog").GetProperty("entries").EnumerateArray().Select(x => x.GetRawText()));
    }

    /// <summary>只读监控页应能看到闲置预留，排队与取消只推送变化的执行分组，并在最后一项取消时归零。</summary>
    /// <returns>真实事件流验证任务。</returns>
    [Fact]
    public async Task WorkerCapacityReportsConfiguredGroupsAndResetsOnlyChangedRows()
    {
        await using var app = await Start(true, configure: services =>
        {
            var options = (SchedulerOptions)services.Single(x => x.ServiceType == typeof(SchedulerOptions)).ImplementationInstance!;
            options.DispatchEnabled = false;
            options.MaxWorkers = 5;
            options.PendingLimit = 50;
            options.WorkerGroups.Add("priority", new() { ReservedWorkers = 2, MaxConcurrency = 3 });
            options.WorkerGroups.Add("bulk", new() { MaxConcurrency = 1 });
            options.CriticalGroups = ["priority"];
            options.ReservedPending = 8;
        });
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var job = await engine.RegisterAsync(new("sample", "noop", Group: "priority"));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        using var ready = JsonDocument.Parse((await ReadEventAsync(reader, timeout.Token)).Data);
        client.DefaultRequestHeaders.Add("X-Scheduler-Stream", ready.RootElement.GetProperty("streamId").GetString());
        var data = await client.GetFromJsonAsync<JsonElement>("/ops/scheduler/api/worker-capacity", timeout.Token);
        Assert.Equal(8, data.GetProperty("health").GetProperty("reservedPending").GetInt32());
        var capacity = data.GetProperty("capacity");
        Assert.Equal(5, capacity.GetProperty("maxWorkers").GetInt32());
        var groups = capacity.GetProperty("groups").EnumerateArray().ToArray();
        Assert.Equal(2, groups.Length);
        var priority = groups.Single(x => x.GetProperty("name").GetString() == "priority");
        Assert.Equal(2, priority.GetProperty("reserved").GetInt32());
        Assert.True(priority.GetProperty("critical").GetBoolean());
        Assert.Equal(3, priority.GetProperty("maxConcurrency").GetInt32());
        Assert.False(data.GetProperty("snapshot").GetProperty("dispatchEnabled").GetBoolean());

        var id = await engine.TriggerNowAsync(job.Id);
        foreach (var expected in new[] { 1, 0 })
        {
            if (expected == 0) await engine.CancelExecutionAsync(id);
            while (true)
            {
                var frame = await ReadEventAsync(reader, timeout.Token);
                if (frame.Event != "change") continue;
                using var json = JsonDocument.Parse(frame.Data);
                if (!json.RootElement.TryGetProperty("capacity", out var patch) || patch.ValueKind != JsonValueKind.Object) continue;
                var row = Assert.Single(patch.GetProperty("groups").EnumerateArray());
                Assert.Equal("priority", row.GetProperty("name").GetString());
                Assert.Equal(expected, row.GetProperty("pending").GetInt32());
                Assert.Equal(expected, json.RootElement.GetProperty("snapshot").GetProperty("pending").GetInt32());
                break;
            }
        }
    }

    /// <summary>通过真实连接核对进程采样、首帧基线和短期缓存，避免后台监控触发业务数据刷新。</summary>
    /// <returns>等待下一次资源推送的异步测试任务。</returns>
    [Fact]
    public async Task HostResourcesShareSamplesAndPushOnlyTheNewPoint()
    {
        await using var app = await Start(false);
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));
        using var ready = JsonDocument.Parse((await ReadEventAsync(reader, timeout.Token)).Data);
        client.DefaultRequestHeaders.Add("X-Scheduler-Stream", ready.RootElement.GetProperty("streamId").GetString());
        const string path = "/ops/scheduler/api/host-resources";
        var first = Assert.Single((await client.GetFromJsonAsync<JsonElement[]>(path, timeout.Token))!);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("cpuPercent").ValueKind);
        Assert.True(first.GetProperty("managedBytes").GetInt64() > 0);
        Assert.Equal(Environment.ProcessorCount, first.GetProperty("processors").GetInt32());
        while (true)
        {
            var frame = await ReadEventAsync(reader, timeout.Token);
            if (frame.Event != "host-resource") continue;
            using var next = JsonDocument.Parse(frame.Data);
            var point = next.RootElement;
            if (point.GetProperty("atUtc").GetString() == first.GetProperty("atUtc").GetString()) continue;
            Assert.InRange(point.GetProperty("cpuPercent").GetDouble(), 0, 100);
            var window = (await client.GetFromJsonAsync<JsonElement[]>(path, timeout.Token))!;
            Assert.Equal(2, window.Length);
            Assert.Equal(point.GetProperty("atUtc").GetString(), window[^1].GetProperty("atUtc").GetString());
            break;
        }

        // 其他页面只读取访问范围，不重新订阅资源。用跨越一次推送周期的窗口检查是否已停发。
        using var access = await client.GetAsync("/ops/scheduler/api/access", timeout.Token);
        access.EnsureSuccessStatusCode();
        using var stopped = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            while ((await ReadEventAsync(reader, stopped.Token)).Event != "host-resource") { }
        });
    }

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

    /// <summary>用真实 SSE 流检查多批手动和自动清理，进度仅计入已提交的数据，且不传出预览凭证。</summary>
    /// <param name="automatic">是否通过虚拟时钟触发自动计划。</param>
    /// <returns>验证中途快照、累计批次和最终状态的异步任务。</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MaintenancePushesCommittedBatches(bool automatic)
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var app = await Start(false, configure: services => services.AddSingleton<TimeProvider>(clock));
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var store = app.Services.GetRequiredService<ISchedulerStore>();
        var old = clock.GetUtcNow().AddDays(-4);
        await store.CommitAsync(new(Entries: Enumerable.Range(0, 2501)
            .Select(_ => new ManagementEntry(Guid.NewGuid(), old, "sensitive-actor", "告警", null, true)).ToArray()), default);
        var ticket = await engine.PreviewMaintenanceAsync(new(HistoryCategory.Alerts, 2));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("ready", (await ReadEventAsync(stream, timeout.Token)).Event);
        Task<MaintenanceRun>? pending = null;
        if (automatic)
        {
            var state = await engine.MaintenanceAsync();
            await engine.ChangeMaintenanceAsync(new(state.Version, state.Policy with { Enabled = true, Audit = 1, Alerts = 2 }));
            clock.Advance(TimeSpan.FromMinutes(1));
        }
        else pending = engine.CleanAsync(ticket.Id);

        long previous = 0;
        var intermediate = false;
        while (true)
        {
            var (name, data) = await ReadEventAsync(stream, timeout.Token);
            if (name != "maintenance-progress") continue;
            Assert.DoesNotContain(ticket.Id.ToString(), data);
            Assert.DoesNotContain("sensitive-actor", data);
            var progress = JsonSerializer.Deserialize<MaintenanceProgress>(data, JsonSerializerOptions.Web)!;
            Assert.Equal(automatic, progress.Automatic);
            Assert.Equal(automatic ? null : 2501L, progress.Expected);
            Assert.InRange(progress.Processed, previous, 2501);
            previous = progress.Processed;
            if (progress.Success.HasValue)
            {
                Assert.True(progress.Success);
                Assert.Equal(2501, progress.Processed);
                Assert.Equal(6, progress.Batches);
                Assert.Equal(automatic ? 2 : 1, progress.Step);
                Assert.Equal(progress.Steps, progress.Step);
                break;
            }
            if (!intermediate && progress.Processed is > 0 and < 2501)
            {
                var current = await engine.MaintenanceAsync();
                Assert.True(current.Running);
                Assert.Equal(progress.RunId, current.Progress?.RunId);
                Assert.True(current.Progress?.Processed >= progress.Processed);
                intermediate = true;
            }
        }
        if (pending != null) await pending;
        Assert.True(intermediate);
        Assert.Null((await engine.MaintenanceAsync()).Progress);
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
        // 即使正在维护也不能向分组账号发送全局清理进度。
        await engine.PruneHistoryAsync(3, false, category: HistoryCategory.Audit);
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

    /// <summary>配置推送要更新运维摘要与当前积压窗口，分组账号不能收到全局历史和操作人。</summary>
    /// <param name="scoped">是否使用仅能查看 east 组的账号。</param>
    /// <returns>经真实事件流读取受权限约束的变更帧。</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SettingsUpdatesRespectScopeAndRefreshBacklog(bool scoped)
    {
        await using var app = await Start(false);
        var engine = app.Services.GetRequiredService<SchedulerEngine>();
        var initial = await engine.SettingsAsync();
        var paused = initial.Policy with { DispatchEnabled = false, AlertDelaySeconds = 0 };
        await engine.ChangeSettingsAsync(new(0, initial.Effective) { Policy = paused });
        var job = await engine.RegisterAsync(new("pending", "noop", Group: "east"));
        await engine.TriggerNowAsync(job.Id);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Admin", "yes");
        if (scoped) client.DefaultRequestHeaders.Add("X-Test-Group", "east");
        using var response = await client.GetAsync(ChangesPath, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var stream = new StreamReader(await response.Content.ReadAsStreamAsync());
        using var ready = JsonDocument.Parse((await ReadEventAsync(stream, timeout.Token)).Data);
        client.DefaultRequestHeaders.Add("X-Scheduler-Stream", ready.RootElement.GetProperty("streamId").GetString());
        using var baseline = JsonDocument.Parse(await client.GetStringAsync(
            "/ops/scheduler/api/executions/page?analysis=unlimited&pageSize=20&page=1", timeout.Token));
        Assert.Equal(1, baseline.RootElement.GetProperty("total").GetInt32());

        await engine.ChangeSettingsAsync(new(1, initial.Effective) { Policy = paused with { AlertDelaySeconds = 3 } });
        using var json = JsonDocument.Parse((await ReadEventAsync(stream, timeout.Token)).Data);
        var frame = json.RootElement;
        Assert.Equal(0, frame.GetProperty("history").GetProperty("total").GetInt32());
        Assert.Equal(3, frame.GetProperty("operations").GetProperty("alertDelaySeconds").GetInt32());
        Assert.False(frame.GetProperty("snapshot").GetProperty("dispatchEnabled").GetBoolean());
        if (scoped) Assert.Equal(JsonValueKind.Null, frame.GetProperty("settings").ValueKind);
        else Assert.Equal(2, frame.GetProperty("settings").GetProperty("revisions").GetArrayLength());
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
