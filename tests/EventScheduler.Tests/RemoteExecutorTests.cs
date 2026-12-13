using EventScheduler.AdminApi.Remote;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Hosting;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace EventScheduler.Tests;

/// <summary>通过独立 ASP.NET 测试宿主验证执行端认证、分片去重与取消。</summary>
public sealed class RemoteExecutorTests
{
    /// <summary>两个节点并行接收分片，重试只补失败片，摘除节点后后续请求转移。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task AuthenticatedShardsAndRetry()
    {
        var token = Guid.NewGuid().ToString("N");
        var calls = new int[2];
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapSchedulerExecutor("/run", token, 2, async (shard, ct) =>
        {
            Interlocked.Increment(ref calls[shard.Index]);
            await Task.Delay(40, ct);
            if (shard.Index == 1 && shard.Attempt == 1) throw new InvalidOperationException();
            return shard.Index.ToString();
        });
        await app.StartAsync();
        using var anonymous = app.GetTestClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/run", new { })).StatusCode);
        using var pool = new RemotePool(app.GetTestServer().CreateHandler());
        pool.Register(new("first", new Uri("https://one/run"), token, 1));
        pool.Register(new("second", new Uri("https://two/run"), token, 1));
        var worker = new RemoteJob(pool);
        var time = DateTimeOffset.UtcNow;
        var context = new JobExecutionContext(Guid.NewGuid(), Guid.NewGuid(), null, "job", "fire", time, time, 1, "{\"shards\":2}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => worker.ExecuteAsync(context, default).AsTask());
        var log = context.Journal.Snapshot().Logs;
        Assert.Contains(log, r => r.Message.Contains("first"));
        Assert.Contains(log, r => r.Message.Contains("second"));
        pool.Remove("second");
        await worker.ExecuteAsync(context with { Attempt = 2 }, default);
        Assert.Equal([1, 2], calls);
        Assert.Equal(100, context.Journal.Snapshot().Progress);
        using var fresh = new RemotePool(app.GetTestServer().CreateHandler());
        fresh.Register(new("new", new Uri("https://one/run"), token, 1));
        await new RemoteJob(fresh).ExecuteAsync(context with { Attempt = 3 }, default);
        Assert.Equal([1, 2], calls);
    }

    /// <summary>过期尝试的响应不可被确认，取消信号传递到远端业务处理器。</summary>
    /// <returns>异步验证任务。</returns>
    [Fact]
    public async Task LateReceiptAndCancellation()
    {
        var token = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.MapSchedulerExecutor("/wait", token, 1, async (_, ct) =>
        {
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { stopped.TrySetResult(); }
            return null;
        });
        app.MapPost("/late", (ShardRequest r) => new ShardReceipt(r.ExecutionId, r.Index, r.Attempt - 1, "late"));
        await app.StartAsync();
        using var pool = new RemotePool(app.GetTestServer().CreateHandler());
        var request = new ShardRequest(Guid.NewGuid(), "job", 0, 1, 2, null);
        var journal = new JobJournal(TimeProvider.System);
        pool.Register(new("node", new Uri("https://node/late"), token, 1));
        await Assert.ThrowsAsync<InvalidOperationException>(() => pool.DispatchAsync(request, journal, default));
        pool.Register(new("node", new Uri("https://node/wait"), token, 1));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var task = pool.DispatchAsync(request, journal, cancel.Token);
        await started.Task.WaitAsync(cancel.Token);
        await cancel.CancelAsync();
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }
}
