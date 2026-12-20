using System.Collections.Concurrent;
using System.Text.Json;
using JobOrbit.Persistence.MySql;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace JobOrbit.Tests;

/// <summary>使用本机临时 HTTP 服务验证从任务保存到调度执行的完整调用链。</summary>
public sealed class HttpJobTests
{
    /// <summary>以真实 MySQL 和可控时钟重启调度器，确保 HTTP 密文和原计划点可以跨宿主实例恢复。</summary>
    /// <returns>验证重启前不发送，同一业务请求重投后仍只发送一次。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task MySqlRecoversEncryptedHttpReservation()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL") ?? throw new InvalidOperationException("Set ES_TEST_MYSQL.");
        var received = new ConcurrentQueue<string>();
        await using var app = Receiver();
        app.MapGet("/notice", (HttpContext ctx) =>
        {
            received.Enqueue(ctx.Request.Headers["X-API-Key"].ToString());
            return Results.NoContent();
        });
        await app.StartAsync();
        var origin = app.Urls.Single();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 17, 59, 0, TimeSpan.Zero));
        var due = clock.GetUtcNow().AddMinutes(30);
        var request = Guid.NewGuid();
        var payload = new { url = origin + "/notice", headers = new Dictionary<string, string> { ["X-API-Key"] = "private-key" } };
        Guid id;
        using (var first = await StartScheduler(origin, connection, clock))
        {
            id = await first.Services.GetRequiredService<IScheduler>().ScheduleAtAsync<HttpJob>(due, payload, request);
            await first.StopAsync();
        }
        using var second = await StartScheduler(origin, connection, clock);
        var engine = second.Services.GetRequiredService<SchedulerEngine>();
        Assert.Equal(id, await engine.ScheduleAfterAsync<HttpJob>(TimeSpan.FromMinutes(1), payload, request));
        var plan = Assert.Single((await engine.DelayedPlansAsync(new(Search: request.ToString()))).Items);
        Assert.Equal(due, plan.ScheduledAtUtc);
        Assert.Equal("HTTP 延迟请求", plan.HttpName);
        Assert.DoesNotContain("private-key", JsonSerializer.Serialize(await engine.GetExecutionAsync(id)));
        Assert.Empty(received);
        clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(ExecutionStatus.Succeeded, (await WaitForCompletion(engine, id)).Status);
        Assert.Equal("private-key", Assert.Single(received));
        await second.StopAsync();
    }

    /// <summary>模拟业务回调，核验延迟、幂等、单次尝试、隔离请求及脱敏记录。</summary>
    /// <returns>本机接收端和调度宿主完成验证的任务。</returns>
    [Fact]
    public async Task HttpReservationsShareOnlyTheDefinitionAndSendOnceWhenDue()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var calls = new ConcurrentQueue<(DateTimeOffset At, string Key, string Body)>();
        await using var app = Receiver();
        app.MapPost("/notify", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            calls.Enqueue((clock.GetUtcNow(), ctx.Request.Headers["X-API-Key"].ToString(), await reader.ReadToEndAsync()));
            return Results.StatusCode(503);
        });
        await app.StartAsync();
        var origin = app.Urls.Single();
        using var host = await StartScheduler(origin, clock: clock);
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        var payload = JsonSerializer.Serialize(new
        {
            url = origin + "/notify", method = "POST",
            headers = new Dictionary<string, string> { ["X-API-Key"] = "private-key" },
            body = new { order = 42, password = "private-body" }
        });
        var requestId = Guid.NewGuid();
        var id = await engine.TriggerHttpAfterAsync(TimeSpan.FromSeconds(2), payload, requestId, "订单通知");
        Assert.Equal(id, await engine.TriggerHttpAfterAsync(TimeSpan.FromMinutes(1), payload, requestId));
        var cancelled = await engine.ScheduleAfterAsync<HttpJob>(TimeSpan.FromMinutes(2), new { url = origin + "/elsewhere" });
        var job = Assert.Single(await engine.ListJobsAsync());
        Assert.True(job.HttpReservationsOnly);
        Assert.Null(job.Definition.PayloadJson);
        var plans = await engine.DelayedPlansAsync();
        Assert.Equal(2, plans.Total);
        Assert.Equal("订单通知", plans.Items[0].HttpName);
        Assert.Equal("scheduled", plans.Items[1].Source);
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(plans));
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(await engine.GetExecutionAsync(id)));
        Assert.Empty(calls);
        Assert.Equal(ExecutionStatus.Cancelled, (await engine.CancelExecutionAsync(cancelled)).Status);
        clock.Advance(TimeSpan.FromSeconds(2));
        var result = await WaitForCompletion(engine, id);
        var call = Assert.Single(calls);
        Assert.True(call.At >= result.ScheduledAtUtc);
        Assert.Equal("private-key", call.Key);
        Assert.Contains("private-body", call.Body);
        var attempt = Assert.Single(result.Attempts);
        Assert.Equal(503, attempt.HttpStatusCode);
        Assert.Equal("***", attempt.Report!.HttpRequest!.Headers["X-API-Key"]);
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(result));
        Assert.Empty((await engine.DelayedPlansAsync()).Items);
        await host.StopAsync();
    }

    /// <summary>非法或无权的首笔预约不能留下空任务，普通入口也不能把共享定义当成可执行的模板。</summary>
    /// <returns>完成授权、校验和共享任务生命周期断言的任务。</returns>
    [Fact]
    public async Task HttpReservationsValidateBeforeCommitAndProtectSharedJob()
    {
        using var host = await StartScheduler("https://example.org");
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        const string payload = """{"url":"https://example.org/check"}""";
        var delay = TimeSpan.FromMinutes(2);
        using (SchedulerAccess.Enter(new("member", ["default"], ["execute"])))
            await Assert.ThrowsAsync<SchedulerAccessDeniedException>(() => engine.TriggerHttpAfterAsync(delay, payload, Guid.NewGuid()));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.TriggerHttpAfterAsync(delay,
            """{"url":"https://other.example.org"}""", Guid.NewGuid()));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.TriggerHttpAfterAsync(delay, "", Guid.NewGuid()));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.TriggerHttpAfterAsync(delay, payload, Guid.Empty));
        Assert.Empty(await engine.ListJobsAsync());
        var id = await engine.TriggerHttpAfterAsync(delay, payload, Guid.NewGuid());
        var job = Assert.Single(await engine.ListJobsAsync());
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.TriggerNowAsync(job.Id));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.AddTriggerAsync(job.Id, new(TriggerKind.Once)));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.UpdateJobAsync(job.Id, job.Definition with { PayloadJson = payload }));
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.SetJobStatusAsync(job.Id, JobStatus.Deleted));
        await engine.SetJobStatusAsync(job.Id, JobStatus.Paused);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.TriggerHttpAfterAsync(delay, payload, Guid.NewGuid()));
        await engine.CancelExecutionAsync(id);
        await host.StopAsync();
    }

    /// <summary>启动时应拒绝空配置、带路径的源地址和其他协议。</summary>
    [Fact]
    public void RejectsInvalidOrigins()
    {
        var builder = new ServiceCollection().AddJobOrbit();
        Assert.Throws<ArgumentException>(() => builder.AddHttpJob());
        Assert.Throws<ArgumentException>(() => builder.AddHttpJob("https://example.org/api"));
        Assert.Throws<ArgumentException>(() => builder.AddHttpJob("file:///data"));
    }

    /// <summary>导出保留动态变量和宿主凭据别名，去掉查询中的密钥、请求头及正文。</summary>
    /// <returns>验证导出配置可以作为暂停任务提交预览。</returns>
    [Fact]
    public async Task HttpTransferPreservesVariablesWithoutCredentials()
    {
        using var host = await StartScheduler("https://example.org");
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        const string payload = """
            {"url":"https://example.org/${jobKey}?token=sensitive-query&date=${today}","method":"POST",
             "credential":"orders","authType":"Bearer","headers":{"X-Custom":"sensitive-header"},
             "body":{"info":"sensitive-body"}}
            """;
        var job = await engine.RegisterAsync(new("orders", "http", PayloadJson: payload));
        var package = await engine.ExportJobsAsync([job.Id]);
        var definition = Assert.Single(package.Jobs).Definition;
        Assert.DoesNotContain("sensitive-", definition.PayloadJson);
        Assert.Contains("${today}", definition.PayloadJson);
        Assert.Contains("${jobKey}", definition.PayloadJson);
        Assert.Contains("orders", definition.PayloadJson);
        var preview = await engine.ImportJobsAsync(new(1, [new(definition with { Key = "copy" }, [])]));
        Assert.Empty(preview.Errors);
        await host.StopAsync();
    }

    /// <summary>新建和修改使用同一校验，避免到定时执行时才发现无效请求。</summary>
    [Fact]
    public async Task ValidatesBeforeRegistrationAndUpdate()
    {
        using var host = await StartScheduler("https://example.org");
        var scheduler = host.Services.GetRequiredService<IScheduler>();
        var good = new JobDefinition("http-test", "http", PayloadJson: """{"url":"https://example.org/"}""");
        var job = await scheduler.RegisterAsync(good);
        foreach (var payload in new[]
        {
            """{"url":"https://example.org.invalid/"}""",
            """{"url":"http://example.org/"}""",
            """{"url":"https://example.org:8081/"}""",
            """{"url":"https://example.org/","method":"TRACE"}""",
            """{"url":"https://example.org/","headers":{"X-Job":null}}""",
            """{"url":"https://example.org/${invalid}"}""",
            """{"url":"https://example.org/","successPath":"data.code"}""",
            """{"url":"https://example.org/","timeZoneId":"Invalid/Zone"}""",
            """{"url":"https://example.org/","headers":{"Host":"other"}}""",
            """{"url":"https://example.org/","headers":{"X-Test":"line\nbreak"}}""",
            """{"url":"https://example.org/","headers":{"bad name":"value"}}""",
            """{"url":"https://example.org/","method":"POST","body":"{"}""",
            """{"url":"https://example.org/","body":"unexpected"}"""
        })
        {
            var bad = good with { Key = "invalid", PayloadJson = payload };
            await Assert.ThrowsAsync<SchedulerValidationException>(() => scheduler.RegisterAsync(bad));
            await Assert.ThrowsAsync<SchedulerValidationException>(() => scheduler.UpdateJobAsync(job.Id, bad with { Key = good.Key }));
        }
        Assert.Equal(good, Assert.Single(await scheduler.ListJobsAsync()).Definition);
        await host.StopAsync();
    }

    /// <summary>真实发送 JSON 和请求头，首次返回 503，确认重试复用执行标识但不携带 Cookie。</summary>
    [Fact]
    public async Task RetriesWithStableExecutionIdAndNoSharedCookies()
    {
        var calls = new ConcurrentQueue<(string Id, string Header, string Body, string Cookies)>();
        await using var app = Receiver();
        app.MapPost("/receive", async (HttpContext context) =>
        {
            var headers = context.Request.Headers;
            using var reader = new StreamReader(context.Request.Body);
            calls.Enqueue((headers["X-EventScheduler-Execution-Id"].ToString(), headers["X-Job"].ToString(),
                await reader.ReadToEndAsync(), headers.Cookie.ToString()));
            context.Response.Cookies.Append("test", "value");
            return calls.Count == 1 ? Results.Text("请稍后重试", statusCode: 503) : Results.Text("已提交");
        });
        await app.StartAsync();
        var origin = app.Urls.Single();
        using var host = await StartScheduler(origin);
        var scheduler = host.Services.GetRequiredService<IScheduler>();
        var json = JsonSerializer.Serialize(new
        {
            method = "POST",
            url = origin + "/receive",
            headers = new Dictionary<string, string> { ["X-Job"] = "report" },
            body = new { value = 42 }
        });
        var job = await scheduler.RegisterAsync(new("submit", "http", PayloadJson: json, Retry: new(2, 1, 1, 0)));
        var id = await scheduler.TriggerNowAsync(job.Id);
        var result = await WaitForCompletion(scheduler, id);
        Assert.Equal(ExecutionStatus.Succeeded, result.Status);
        Assert.Equal(2, calls.Count);
        Assert.All(calls, call => Assert.Equal((id.ToString("D"), "report", """{"value":42}""", ""), call));
        Assert.Contains("503", result.Attempts[0].Error);
        Assert.Equal("http5xx", result.Attempts[0].FailureKind);
        Assert.Null(ExecutionFact.From(result).Cause);
        Assert.Equal("请稍后重试", result.Attempts[0].Report!.Result);
        Assert.Equal("已提交", result.Attempts[1].Report!.Result);
        Assert.All(result.Attempts, attempt =>
        {
            var request = Assert.IsType<HttpRequestReport>(attempt.Report!.HttpRequest);
            Assert.Equal(id.ToString("D"), request.Headers["X-EventScheduler-Execution-Id"]);
            Assert.Equal("report", request.Headers["X-Job"]);
            Assert.Equal(42, JsonDocument.Parse(request.Body!).RootElement.GetProperty("value").GetInt32());
        });
        await host.StopAsync();
    }

    /// <summary>重定向作为失败处理，错误消息与正文隔离。</summary>
    [Fact]
    public async Task DoesNotFollowRedirectsOrLeakBodyIntoError()
    {
        await using var app = Receiver();
        app.MapGet("/other", () => Results.Ok());
        app.MapGet("/", () => Results.Redirect("/other"));
        app.MapGet("/fail", () => Results.Text("private-response", statusCode: 400));
        await app.StartAsync();
        var origin = app.Urls.Single();
        using var host = await StartScheduler(origin);
        var scheduler = host.Services.GetRequiredService<IScheduler>();
        foreach (var (path, status) in new[] { ("/", "302"), ("/fail", "400") })
        {
            var json = JsonSerializer.Serialize(new { url = origin + path + "?q=private-query" });
            var job = await scheduler.RegisterAsync(new("check-" + status, "http", PayloadJson: json, Retry: new(1)));
            var result = await WaitForCompletion(scheduler, await scheduler.TriggerNowAsync(job.Id));
            Assert.Equal(ExecutionStatus.Failed, result.Status);
            Assert.Contains(status, result.Error);
            Assert.DoesNotContain("private", result.Error);
            if (status == "400")
            {
                var attempt = Assert.Single(result.Attempts);
                Assert.Equal("private-response", attempt.Report!.Result);
                Assert.Equal(400, attempt.HttpStatusCode);
                Assert.Equal("http4xx", attempt.FailureKind);
            }
        }
        await host.StopAsync();
    }

    /// <summary>手动取消应中断正在等待响应头的连接，释放工作线程。</summary>
    [Fact]
    public async Task CancelsPendingHttpRequest()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = Receiver();
        app.MapGet("/", async (HttpContext context) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        await app.StartAsync();
        var origin = app.Urls.Single();
        using var host = await StartScheduler(origin);
        var scheduler = host.Services.GetRequiredService<IScheduler>();
        var job = await scheduler.RegisterAsync(new("cancel-http", "http", PayloadJson: JsonSerializer.Serialize(new { url = origin })));
        var id = await scheduler.TriggerNowAsync(job.Id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("GET", (await scheduler.GetExecutionAsync(id))!.LiveReport?.HttpRequest?.Method);
        await scheduler.CancelExecutionAsync(id);
        var cancelled = await WaitForCompletion(scheduler, id);
        Assert.Equal(ExecutionStatus.Cancelled, cancelled.Status);
        Assert.Equal(origin + "/", Assert.Single(cancelled.Attempts).Report?.HttpRequest?.Url);
        await host.StopAsync();
    }

    /// <summary>测试请求与正式执行共用业务校验，正式执行还保留递归脱敏的 JSON 结果。</summary>
    /// <returns>本机接收端及临时调度器的异步测试任务。</returns>
    [Fact]
    public async Task ChecksBusinessResponseAndUsesScheduledDate()
    {
        await using var app = Receiver();
        app.MapGet("/check", (string day, string name) => Results.Json(new { data = new { day, name }, nested = new[] { new { access_token = "private-response" } } }));
        await app.StartAsync();
        using var host = await StartScheduler(app.Urls.Single());
        var handler = host.Services.GetRequiredService<HttpJob>();
        var url = app.Urls.Single() + "/check?day=${today}&name=${jobKey}";
        var test = JsonSerializer.Serialize(new { url, successPath = "$.data.name", successValue = "preview" });
        Assert.True((await handler.TestAsync(test, null, default)).Success);
        Assert.False((await handler.TestAsync(test, "other", default)).Success);
        var payload = JsonSerializer.Serialize(new { url, successPath = "data.day", successValue = "2025-04-02" });
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        var job = await engine.RegisterAsync(new("check", "http", PayloadJson: payload, Retry: new(1)));
        var day = new DateOnly(2025, 4, 2);
        var id = Assert.Single(await engine.RunPlanAsync(job.Id, new(Guid.NewGuid(), FromDate: day, ToDate: day)));
        var record = await WaitForCompletion(engine, id);
        Assert.Equal(ExecutionStatus.Succeeded, record.Status);
        Assert.DoesNotContain("private-response", JsonSerializer.Serialize(record));
        var report = Assert.Single(record.Attempts).Report!;
        using var response = JsonDocument.Parse(report.Result!);
        Assert.Equal("2025-04-02", response.RootElement.GetProperty("data").GetProperty("day").GetString());
        Assert.Equal("***", response.RootElement.GetProperty("nested")[0].GetProperty("access_token").GetString());
        Assert.Contains("HTTP 200", report.ResultSummary);
        await host.StopAsync();
    }

    /// <summary>验证正文记录可关闭、无内容和二进制响应可跳过、文本截断及业务失败时仍有结果。</summary>
    /// <returns>针对本地临时接收端的异步测试任务。</returns>
    [Fact]
    public async Task RecordsOptionalBoundedResponsePerAttempt()
    {
        await using var app = Receiver();
        app.MapGet("/text", () => Results.Text(new string('字', 17000)));
        app.MapGet("/empty", () => Results.NoContent());
        app.MapGet("/binary", () => Results.Bytes(new byte[] { 1, 2, 3 }, "application/octet-stream"));
        app.MapGet("/large", () => Results.Text(new string('a', 270000)));
        app.MapGet("/business", () => Results.Json(new { code = 1, message = "未完成" }));
        await app.StartAsync();
        using var host = await StartScheduler(app.Urls.Single());
        var scheduler = host.Services.GetRequiredService<IScheduler>();
        foreach (var path in new[] { "text", "empty", "binary", "large", "disabled", "business" })
        {
            var url = app.Urls.Single() + "/" + (path == "disabled" ? "text" : path);
            var payload = JsonSerializer.Serialize(new
            {
                url,
                saveResponse = path != "disabled",
                successPath = path == "business" ? "code" : null,
                successValue = "0"
            });
            var job = await scheduler.RegisterAsync(new(path, "http", PayloadJson: payload, Retry: new(1)));
            var record = await WaitForCompletion(scheduler, await scheduler.TriggerNowAsync(job.Id));
            var report = Assert.Single(record.Attempts).Report!;
            Assert.Equal(path == "business" ? ExecutionStatus.Failed : ExecutionStatus.Succeeded, record.Status);
            Assert.Equal(path == "text", report.ResultTruncated);
            if (path == "text") Assert.Equal(16384, report.Result!.Length);
            else if (path == "business")
            {
                Assert.Contains("未完成", report.Result);
                Assert.Equal("validation", ExecutionFact.From(record).Cause);
            }
            else Assert.Null(report.Result);
            Assert.NotEmpty(report.ResultSummary!);
        }
        await host.StopAsync();
    }

    /// <summary>核对服务端实际收到的请求，确保参数展开、脱敏与原始快照重放互不影响。</summary>
    /// <returns>本机 HTTP 请求、历史查询和重放的异步测试任务。</returns>
    [Fact]
    public async Task CapturesExpandedRequestWithoutLeakingOrResendingMaskedValues()
    {
        var received = new ConcurrentQueue<(string Key, string Query, string Body)>();
        await using var app = Receiver();
        app.MapPost("/token/{value}", async (HttpContext ctx) =>
        {
            using var reader = new StreamReader(ctx.Request.Body);
            received.Enqueue((ctx.Request.Headers["X-API-Key"].ToString(), ctx.Request.Query["access_token"].ToString(),
                await reader.ReadToEndAsync()));
            return Results.Json(new { ok = true });
        });
        await app.StartAsync();
        var origin = app.Urls.Single();
        using var host = await StartScheduler(origin);
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        var payload = JsonSerializer.Serialize(new
        {
            url = origin + "/token/sensitive-path?day=${today}&access_token=sensitive-query&access%5Ftoken=sensitive-duplicate",
            method = "POST",
            saveResponse = false,
            headers = new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer sensitive-auth",
                ["Cookie"] = "session=sensitive-cookie",
                ["X-API-Key"] = "sensitive-header",
                ["X-Job"] = "${jobKey}"
            },
            body = new
            {
                rows = new[] { new { clientSecret = "sensitive-secret", password = "sensitive-pwd", amount = 42 } },
                execution = "${executionId}",
                phone = "13800000000"
            }
        });
        var job = await engine.RegisterAsync(new("request-check", "http", PayloadJson: payload, Retry: new(1)));
        var date = new DateOnly(2025, 6, 11);
        var first = Assert.Single(await engine.RunPlanAsync(job.Id, new(Guid.NewGuid(), FromDate: date, ToDate: date)));
        var firstResult = await WaitForCompletion(engine, first);
        await engine.UpdateJobAsync(job.Id, job.Definition with { PayloadJson = JsonSerializer.Serialize(new { url = origin }) });
        var replay = Assert.Single(await engine.RunPlanAsync(job.Id, new(Guid.NewGuid(), ReplayId: first)));
        foreach (var record in new[] { firstResult, await WaitForCompletion(engine, replay) })
        {
            Assert.Equal(ExecutionStatus.Succeeded, record.Status);
            var report = Assert.Single(record.Attempts).Report!;
            Assert.Null(report.Result);
            var request = Assert.IsType<HttpRequestReport>(report.HttpRequest);
            Assert.Equal("POST", request.Method);
            Assert.Contains("/token/***?day=2025-06-11", request.Url);
            Assert.Equal(3, request.Url.Split("***").Length - 1);
            Assert.Equal("***", request.Headers["Authorization"]);
            Assert.Equal("***", request.Headers["X-API-Key"]);
            Assert.Equal("***", request.Headers["Cookie"]);
            Assert.Equal("request-check", request.Headers["X-Job"]);
            Assert.Contains("application/json", request.Headers["Content-Type"]);
            Assert.Equal(record.Id.ToString(), request.Headers["X-EventScheduler-Execution-Id"]);
            using var json = JsonDocument.Parse(request.Body!);
            Assert.Equal(42, json.RootElement.GetProperty("rows")[0].GetProperty("amount").GetInt32());
            Assert.Equal(record.Id.ToString(), json.RootElement.GetProperty("execution").GetString());
            Assert.DoesNotContain("sensitive-", JsonSerializer.Serialize(record));
            Assert.DoesNotContain("13800000000", request.Body);
        }
        Assert.Equal(2, received.Count);
        Assert.All(received, call =>
        {
            Assert.Equal("sensitive-header", call.Key);
            Assert.Contains("sensitive-query", call.Query);
            Assert.Contains("sensitive-secret", call.Body);
        });
        await host.StopAsync();
    }

    /// <summary>表单、XML、自由文本和过长正文都在发送副本上完成脱敏，不能回退到不安全的原文。</summary>
    /// <param name="format">请求体媒体类型。</param><param name="body">待检测的请求内容。</param>
    /// <param name="expected">应保留的字段或提示。</param><returns>异步执行并读取持久化报告。</returns>
    [Theory]
    [InlineData("application/x-www-form-urlencoded", "name=demo&pass%77ord=sensitive-value&pwd=sensitive-pwd", "name=demo")]
    [InlineData("application/xml", "<order token='sensitive-token'><password>sensitive-pwd</password><id>42</id></order>", "<id>42</id>")]
    [InlineData("application/xml", "<bad><pwd>sensitive-bad", "已隐藏")]
    [InlineData("text/plain", "Authorization: Bearer sensitive-value", "***")]
    [InlineData("text/plain", "邮件接收人 a@b.cn", "邮件接收人 ***")]
    [InlineData("text/plain", "long", "普通文本")]
    public async Task CapturesSafeRequestBody(string format, string body, string expected)
    {
        await using var app = Receiver();
        app.MapPost("/", () => Results.NoContent());
        await app.StartAsync();
        using var host = await StartScheduler(app.Urls.Single());
        var engine = host.Services.GetRequiredService<IScheduler>();
        var payload = JsonSerializer.Serialize(new
        {
            url = app.Urls.Single(),
            method = "POST",
            contentType = format,
            body = body == "long" ? "普通文本" + new string('x', 17000) : body
        });
        var job = await engine.RegisterAsync(new("formats", "http", PayloadJson: payload, Retry: new(1)));
        var record = await WaitForCompletion(engine, await engine.TriggerNowAsync(job.Id));
        Assert.Equal(ExecutionStatus.Succeeded, record.Status);
        var request = Assert.Single(record.Attempts).Report!.HttpRequest!;
        Assert.Equal(body == "long", request.BodyTruncated);
        Assert.Contains(expected, request.Body);
        Assert.DoesNotContain("sensitive-", request.Body);
        Assert.True(request.Body?.Length <= 16384);
        await host.StopAsync();
    }

    [Theory]
    [InlineData("Bearer")]
    [InlineData("Basic")]
    [InlineData("ApiKeyHeader")]
    [InlineData("ApiKeyQuery")]
    public async Task BoundCredentialsRotateWithoutReturningValues(string type)
    {
        await using var app = Receiver();
        var received = new ConcurrentQueue<string>();
        app.MapGet("/bound", (HttpContext ctx) =>
        {
            received.Enqueue(ctx.Request.Headers.Authorization.ToString() + ctx.Request.Headers["X-Access"] + ctx.Request.Query["X-Access"]);
            return Results.Json(new { password = "never-visible" }, statusCode: 201);
        });
        await app.StartAsync();
        var origin = app.Urls.Single();
        using var host = await StartScheduler(origin);
        var section = type == "Basic" ? "JobOrbit" : "Scheduler";
        var config = host.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>().GetSection(section + ":HttpCredentials:sample");
        config["JobKey"] = "auth";
        config["Url"] = origin + "/bound";
        config["Method"] = "GET";
        config["Type"] = type;
        config["Name"] = "X-Access";
        var scheduler = host.Services.GetRequiredService<IScheduler>();
        var payload = JsonSerializer.Serialize(new { url = origin + "/bound", credential = "sample", authType = type, successStatus = 200, retryStatuses = new[] { 503 } });
        var job = await scheduler.RegisterAsync(new("auth", "http", PayloadJson: payload));
        foreach (var value in new[] { "sensitive-one", "sensitive-two" })
        {
            config["Value"] = value;
            var result = await WaitForCompletion(scheduler, await scheduler.TriggerNowAsync(job.Id));
            Assert.Equal(ExecutionStatus.Failed, result.Status);
            Assert.Single(result.Attempts);
            Assert.True(received.TryDequeue(out var actual));
            var sent = type == "Basic" ? Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(value)) : value;
            Assert.Contains(sent, actual);
            Assert.DoesNotContain(sent, JsonSerializer.Serialize(result));
            Assert.Null(result.Attempts[0].Report!.Result);
        }
        var handler = host.Services.GetRequiredService<HttpJob>();
        await Assert.ThrowsAsync<SchedulerValidationException>(() => handler.TestAsync(payload, "other", default));
        var preview = await handler.TestAsync(JsonSerializer.Serialize(new { url = origin + "/bound" }), "auth", default);
        Assert.DoesNotContain("never-visible", preview.Preview);
        Assert.Contains("***", preview.Preview);
        await host.StopAsync();
    }

    /// <summary>验证单次 HTTP 预约遵守限流冷却时间且释放执行槽，每次重试复用执行标识。</summary>
    /// <returns>断言退避、取消、次数和成功响应。</returns>
    [Fact]
    public async Task ReservationHonorsRetryAfterAndDoesNotBlockWorkers()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var calls = new ConcurrentQueue<string>();
        await using var server = Receiver();
        server.MapGet("/retry", (HttpContext ctx) =>
        {
            calls.Enqueue(ctx.Request.Headers["X-EventScheduler-Execution-Id"].ToString());
            if (calls.Count > 1) return Results.Ok();
            ctx.Response.Headers.RetryAfter = "12";
            return Results.StatusCode(429);
        });
        await server.StartAsync();
        var origin = server.Urls.Single();
        using var host = await StartScheduler(origin, clock: clock);
        var s = host.Services.GetRequiredService<SchedulerEngine>();
        var id = await s.ScheduleAfterAsync<HttpJob>(TimeSpan.FromSeconds(1),
            new { url = origin + "/retry", retryStatuses = new[] { 429 }, reservationRetry = new RetryPolicy(2, 1, 30, 0) });
        clock.Advance(TimeSpan.FromSeconds(1));
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while ((await s.GetSnapshotAsync(wait.Token)).RetryWaiting != 1) await Task.Delay(10, wait.Token);
        var row = await s.GetExecutionAsync(id);
        Assert.Equal(clock.GetUtcNow().AddSeconds(12), row!.NextRetryAtUtc);
        Assert.Equal(0, (await s.GetSnapshotAsync()).Running);
        clock.Advance(TimeSpan.FromSeconds(11));
        Assert.Single(calls);
        clock.Advance(TimeSpan.FromSeconds(1));
        var result = await WaitForCompletion(s, id);
        Assert.Equal(ExecutionStatus.Succeeded, result.Status);
        Assert.Equal(2, result.Attempts.Length);
        Assert.Equal(2, calls.Count);
        Assert.All(calls, key => Assert.Equal(id.ToString(), key));
        await host.StopAsync();
    }

    /// <summary>请求方不能早于服务端给出的时间重试，也不能把未允许的客户端错误重发。</summary>
    /// <param name="status">模拟的返回状态码。</param><param name="wait">下游要求的最小等待秒数。</param>
    /// <returns>确认只发出一次，且不占用重试队列。</returns>
    [Theory]
    [InlineData(429, 61)]
    [InlineData(400, 1)]
    public async Task ReservationRefusesUnsafeRetry(int status, int wait)
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var server = Receiver();
        var calls = 0;
        server.MapGet("/reject", (HttpContext ctx) =>
        {
            Interlocked.Increment(ref calls);
            ctx.Response.Headers.RetryAfter = wait.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return Results.StatusCode(status);
        });
        await server.StartAsync();
        var origin = server.Urls.Single();
        using var host = await StartScheduler(origin, clock: clock);
        var s = host.Services.GetRequiredService<SchedulerEngine>();
        var id = await s.ScheduleAfterAsync<HttpJob>(TimeSpan.FromSeconds(1),
            new { url = origin + "/reject", retryStatuses = new[] { 429 }, reservationRetry = new RetryPolicy(3, 1, 60, 0) });
        clock.Advance(TimeSpan.FromSeconds(1));
        var result = await WaitForCompletion(s, id);
        Assert.Equal(ExecutionStatus.Failed, result.Status);
        Assert.Single(result.Attempts);
        Assert.Equal(1, calls);
        Assert.Equal(0, (await s.GetSnapshotAsync()).RetryWaiting);
        await host.StopAsync();
    }

    // 由操作系统分配测试端口，避免占用开发者正在使用的示例地址。
    private static WebApplication Receiver()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        return builder.Build();
    }

    private static async Task<IHost> StartScheduler(string origin, string? connection = null, TimeProvider? clock = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        var scheduler = builder.Services.AddJobOrbit().AddHttpJob(origin);
        if (connection != null) scheduler.UseMySql(connection);
        if (clock != null) scheduler.UseClock(clock);
        var host = builder.Build();
        await host.StartAsync();
        return host;
    }

    private static async Task<ExecutionRecord> WaitForCompletion(IScheduler scheduler, Guid id)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var record = await scheduler.GetExecutionAsync(id, timeout.Token);
            if (record is { IsTerminal: true }) return record;
            await Task.Delay(20, timeout.Token);
        }
    }
}
