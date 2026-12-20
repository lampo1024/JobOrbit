using System.Diagnostics;
using JobOrbit.Persistence.MySql;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Xunit.Abstractions;

namespace JobOrbit.Tests;

/// <summary>使用隔离宿主和可控存储，模拟积压恢复、存储中断与调度器退出，验证不连带停止业务服务。</summary>
public sealed class HostResilienceTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>模拟业务处理器，使用独立标识验证停机到期、上次中断与正常新任务的派发次数。</summary>
    private sealed class Handler : IScheduledJob
    {
        /// <summary>不引入业务耗时，实际执行次数由存储中的尝试记录核验。</summary>
        /// <param name="context">恢复后的执行快照。</param><param name="ct">停机信号。</param>
        /// <returns>已成功完成的模拟调用。</returns>
        public ValueTask ExecuteAsync(JobExecutionContext context, CancellationToken ct) => ValueTask.CompletedTask;
    }

    private static IHost Build(ISchedulerStore store, bool wait = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddJobOrbit(o => o.WaitForStartup = wait).UseClock(new FakeTimeProvider(Now))
            .AddJob<Handler>("probe").UseStore(_ => store);
        return builder.Build();
    }

    /// <summary>集中到期的订单共享同一个处理器。无论积压数量如何，面板窗口和排队容量均保持有界。</summary>
    /// <returns>记录启动、进程累计分配及并发读取耗时，不对不同硬件设固定延迟阈值。</returns>
    [Fact]
    public async Task RestoreBacklogAndServeSmallWindows()
    {
        const int count = 20000;
        var job = new JobRecord(Guid.NewGuid(), 1, new("orders", "probe"), JobStatus.Active, Now, Now);
        var store = new MemorySchedulerStore();
        await store.OpenAsync(default);
        var rows = Enumerable.Range(0, count + 2).Select(i =>
            new ExecutionRecord(Guid.NewGuid(), job.Id, null, 1, $"scheduled:{job.Id:N}:{Guid.NewGuid():N}",
                job.Definition, i < 2 ? Now.AddSeconds(-1) : Now.AddHours(1), Now.AddTicks(i - count - 2),
                i == 0 ? ExecutionStatus.Running : ExecutionStatus.Delayed,
                Attempt: i == 0 ? 1 : 0, Attempts: [])).ToArray();
        await store.CommitAsync(new(Jobs: [job], Executions: rows), default);
        await store.DisposeAsync();
        using var host = Build(store);
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        var allocated = GC.GetTotalAllocatedBytes();
        var timer = Stopwatch.StartNew();
        await host.StartAsync(ct);
        output.WriteLine($"Recovery: {count + 2} rows, {timer.ElapsedMilliseconds} ms, allocated {(GC.GetTotalAllocatedBytes() - allocated) / 1048576.0:F1} MiB");
        foreach (var row in rows.Take(2))
        {
            while ((await engine.GetExecutionAsync(row.Id, ct))?.IsTerminal != true) await Task.Delay(5, ct);
            var done = await engine.GetExecutionAsync(row.Id, ct);
            Assert.Equal(ExecutionStatus.Succeeded, done!.Status);
            Assert.Equal(row.Attempt + 1, done.Attempts.Length);
        }
        timer.Restart();
        var reads = Enumerable.Range(0, 100).Select(i => engine.DelayedPlansAsync(new(i + 1, 100), ct)).ToArray();
        var immediate = await engine.TriggerNowAsync(job.Id, ct: ct);
        var pages = await Task.WhenAll(reads);
        while ((await engine.GetExecutionAsync(immediate, ct))?.IsTerminal != true) await Task.Delay(5, ct);
        output.WriteLine($"100 pages + one execution: {timer.ElapsedMilliseconds} ms");
        Assert.Equal(10000, pages.SelectMany(p => p.Items).Select(p => p.Id).Distinct().Count());
        Assert.All(pages, p => Assert.Equal(count, p.Total));
        var filtered = await engine.DelayedPlansAsync(new(1900, 15, job.Id, "scheduled"), ct);
        Assert.Equal(1334, filtered.Page);
        Assert.Equal(5, filtered.Items.Length);
        Assert.Equal(count, (await engine.GetSnapshotAsync(ct)).Delayed);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.DelayedPlansAsync(new(PageSize: 101), ct));
        await host.StopAsync(ct);
    }

    /// <summary>读回真实 MySQL 快照，检验数据库连接、所有权验证、反序列化和调度索引一起恢复的开销。</summary>
    /// <returns>校验预约没有提前执行，记录测试环境恢复耗时。</returns>
    [Fact, Trait("Category", "MySql")]
    public async Task MySqlRestoresFutureReservations()
    {
        var connection = Environment.GetEnvironmentVariable("ES_TEST_MYSQL") ?? throw new InvalidOperationException("Set ES_TEST_MYSQL.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var id = Guid.NewGuid();
        var job = new JobRecord(id, 1, new($"restore-{id:N}", "probe"), JobStatus.Active, Now, Now);
        var rows = Enumerable.Range(0, 1000).Select(i =>
            new ExecutionRecord(Guid.NewGuid(), id, null, 1, $"scheduled:{id:N}:{Guid.NewGuid():N}",
                job.Definition, Now.AddHours(1), Now.AddTicks(i - 1000), ExecutionStatus.Delayed, Attempts: [])).ToArray();
        await using (var seed = new MySqlSchedulerStore(connection))
        {
            await seed.OpenAsync(ct);
            await seed.CommitAsync(new(Jobs: [job], Executions: rows), ct);
        }
        // 低于实际积压时必须完整拒绝，下一次使用足够容量恢复时仍然能读到所有订单。
        await using (var limited = new MySqlSchedulerStore(connection, new() { MaxRecoveryExecutions = 999 }))
            await Assert.ThrowsAsync<SchedulerValidationException>(() => limited.OpenAsync(ct));
        using var host = Build(new MySqlSchedulerStore(connection));
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        var timer = Stopwatch.StartNew();
        await host.StartAsync(ct);
        output.WriteLine($"MySQL recovery: 1000 reservations, {timer.ElapsedMilliseconds} ms");
        var page = await engine.DelayedPlansAsync(new(JobId: id), ct);
        Assert.Equal(rows.Length, page.Total);
        Assert.Equal(15, page.Items.Length);
        Assert.All(page.Items, p => Assert.Equal(Now.AddHours(1), p.ScheduledAtUtc));
        await host.StopAsync(ct);
        // 相同到期时间跨越多个分页边界，索引必须覆盖全部预约，正文只在读取明细或唤醒时加载。
        using (var cold = Build(new MySqlSchedulerStore(connection, new() { RecoveryPageSize = 128, RecoveryBytesLimit = 67108864 })))
        {
            var compact = cold.Services.GetRequiredService<SchedulerEngine>();
            timer.Restart();
            await cold.StartAsync(ct);
            output.WriteLine($"MySQL paged recovery: 1000 reservations, {timer.ElapsedMilliseconds} ms");
            Assert.True(compact.ReadHealth().ColdReservations >= rows.Length);
            Assert.Equal(rows.Length, (await compact.DelayedPlansAsync(new(JobId: id), ct)).Total);
            Assert.Equal(rows[^1].Id, (await compact.GetExecutionAsync(rows[^1].Id, ct))!.Id);
            await cold.StopAsync(ct);
        }
        // 同一测试数据库还要运行其他宿主，不让这些测试预约在后续测试里触发。
        await using var cleanup = new MySqlSchedulerStore(connection);
        await cleanup.OpenAsync(ct);
        await cleanup.CommitAsync(new(Executions: rows.Select(row => row with
        {
            Version = 2, Status = ExecutionStatus.Cancelled, CompletedAtUtc = Now
        }).ToArray()), ct);
    }

    /// <summary>业务启动不依赖存储就绪；存储故障后不继续接单，不触发整个 Host 停止。</summary>
    /// <param name="atStartup">为真时在开库阶段注入故障，否则在首次提交时注入。</param>
    /// <returns>验证运行时与后台启动失败时的宿主生命周期。</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IsolateSchedulerFailure(bool atStartup)
    {
        var store = new BrokenStore(atStartup);
        using var host = Build(store, false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await host.StartAsync(timeout.Token);
        var engine = host.Services.GetRequiredService<SchedulerEngine>();
        store.OpenGate.SetResult();
        if (!atStartup)
            await Assert.ThrowsAsync<IOException>(() => engine.RegisterAsync(new("sample", "probe")));
        await engine.ExecuteTask!.WaitAsync(timeout.Token);
        Assert.False(host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested);
        Assert.Equal("failed", host.Services.GetRequiredService<JobOrbitWorkLog>().Current().State);
        await Assert.ThrowsAsync<SchedulerValidationException>(() => engine.GetSnapshotAsync());
        await host.StopAsync(timeout.Token);
    }

    /// <summary>故障注入存储。开库信号由测试在宿主已启动后发出，避免以固定等待时间猜测启动状态。</summary>
    private sealed class BrokenStore(bool atStartup) : ISchedulerStore
    {
        public TaskCompletionSource OpenGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>等待模拟的数据库连接并在指定阶段注入异常。</summary>
        /// <param name="ct">停止信号。</param><returns>空存储快照。</returns>
        public async Task<StoreSnapshot> OpenAsync(CancellationToken ct)
        {
            await OpenGate.Task.WaitAsync(ct);
            return atStartup ? throw new IOException() : new([], [], []);
        }

        /// <summary>模拟提交结果不确定。</summary>
        /// <param name="change">待提交变更。</param><param name="ct">取消令牌。</param><returns>故障任务。</returns>
        public Task CommitAsync(StoreChange change, CancellationToken ct) => Task.FromException(new IOException());
        /// <inheritdoc/>
        public Task<ExecutionRecord?> FindExecutionAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        /// <inheritdoc/>
        public Task<ExecutionRecord?> FindByFireKeyAsync(string key, CancellationToken ct) => throw new NotSupportedException();
        /// <inheritdoc/>
        public Task<IReadOnlyList<ExecutionRecord>> HistoryAsync(Guid? jobId, int limit, CancellationToken ct) => throw new NotSupportedException();
        /// <inheritdoc/>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
