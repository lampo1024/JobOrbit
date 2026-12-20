using System.Threading.Channels;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JobOrbit;

public sealed partial class SchedulerEngine
{
    private int JobLimit(Guid id) => _jobs[id].Definition.Concurrency switch
    {
        ConcurrencyPolicy.AllowConcurrent => _options.MaxWorkers,
        ConcurrencyPolicy.LimitedConcurrent => _jobs[id].Definition.MaxConcurrency,
        _ => 1
    };
    private void MarkReady(Guid jobId)
    {
        if (_pending.ContainsKey(jobId) && _runningByJob.GetValueOrDefault(jobId) < JobLimit(jobId)
            && _readySince.TryAdd(jobId, _dispatched)) _readyJobs.AddLast(jobId);
    }
    private async Task DispatchAsync()
    {
        _rateWakeAt = null;
        // 暂停时继续接收命令和到期事件。恢复后沿用原来的待执行队列与幂等键。
        if (!_policy.DispatchEnabled) return;
        while (_running.Count < _policy.ConcurrencyLimit && _readyJobs.Count > 0 && !_stop.IsCancellationRequested)
        {
            if (!RateAvailable() || PickReady() is not { } e) break;
            var jobId = e.JobId;
            var running = e with
            {
                Version = e.Version + 1,
                Status = ExecutionStatus.Running,
                Attempt = e.Attempt + 1,
                StartedAtUtc = Now,
                NextRetryAtUtc = null,
                Error = null
            };
            // 先持久化 Running，再交给 Worker；如果中途崩溃，启动恢复可识别。
            await CommitAsync(new(Executions: [running]));
            var source = new CancellationTokenSource();
            // 尝试结束前的日志只存在内存中，单独通知详情，避免反复查询整张执行表。
            var journal = new JobJournal(_clock)
            {
                Changed = () => Changes.Publish((batch, access) =>
                {
                    if (access.Contains(running.Snapshot.Group)) batch.Journals.Add(running.Id);
                })
            };
            _running.Add(e.Id, new(source, journal));
            _dispatched++;
            if (_limits.DispatchesPerSecond > 0) _dispatchTimes.Enqueue(_clock.GetTimestamp());
            AccountWorker(e.Snapshot.Group, 1);
            ChangeCount(_runningByJob, jobId, 1);
            if (!_work.Writer.TryWrite(new(running, source.Token, journal))) throw new InvalidOperationException("Worker channel invariant violated.");
            MarkReady(jobId);
            var alertDelay = _jobs[e.JobId].Definition.Alerts?.DelaySeconds ?? _policy.AlertDelaySeconds;
            if (alertDelay > 0 && e.Attempt == 0 && e.FireKey.StartsWith("time:", StringComparison.Ordinal))
                _alerts.Health(_jobs[e.JobId], "调度延迟过高", (Now - e.ScheduledAtUtc).TotalSeconds >= alertDelay, Now);
            SchedulerTelemetry.Delay.Record(Math.Max(0, (Now - e.ScheduledAtUtc).TotalMilliseconds));
        }
    }
    private async Task WorkerAsync(CancellationToken stop)
    {
        try
        {
            await foreach (var item in _work.Reader.ReadAllAsync(stop))
            {
                using var mask = ExecutionRedaction.Enter(_options.SensitiveFields);
                var e = item.Execution;
                var outcome = AttemptOutcome.Succeeded;
                string? error = null;
                var canRetry = true;
                TimeSpan? retryAfter = null;
                string? failureKind = null;
                string? stackTrace = null;
                int? httpStatus = null;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(e.Snapshot.TimeoutSeconds), _clock);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, item.CancelToken, timeout.Token);
                var token = linked.Token;
                var startStamp = _clock.GetTimestamp();
                using var activity = SchedulerTelemetry.ActivitySource.StartActivity("scheduler.execute", ActivityKind.Internal);
                activity?.SetTag("scheduler.job.key", e.Snapshot.Key);
                activity?.SetTag("scheduler.execution.id", e.Id.ToString());
                activity?.SetTag("scheduler.attempt", e.Attempt);
                try
                {
                    token.ThrowIfCancellationRequested();
                    await using var scope = _scopes.CreateAsyncScope();
                    var handlerType = _registry.GetHandler(e.Snapshot.HandlerKey);
                    var handler = (IScheduledJob)scope.ServiceProvider.GetRequiredService(handlerType);
                    var context = new JobExecutionContext(e.Id, e.JobId, e.TriggerId, e.Snapshot.Key, e.FireKey,
                        e.ScheduledAtUtc, e.StartedAtUtc!.Value, e.Attempt, _httpPayload?.Read(e) ?? e.Snapshot.PayloadJson)
                    { Journal = item.Journal };
                    LogAttempt(e, "Running", Now);
                    item.Journal.Log($"开始第 {e.Attempt} 次尝试，处理器 {e.Snapshot.HandlerKey}");
                    JobExecutionDelegate pipeline = handler.ExecuteAsync;
                    foreach (var middleware in scope.ServiceProvider.GetServices<IJobExecutionMiddleware>().Reverse())
                    {
                        var next = pipeline;
                        var current = middleware;
                        pipeline = (ctx, ct) => current.InvokeAsync(ctx, next, ct);
                    }
                    // Worker 任务可能在读取已缓冲消息时同步启动，避免业务同步段占用调度器调用栈。
                    await pipeline(context, token);
                    token.ThrowIfCancellationRequested();
                    item.Journal.Report(100);
                }
                catch (Exception ex)
                {
                    outcome = stop.IsCancellationRequested ? AttemptOutcome.Interrupted : item.CancelToken.IsCancellationRequested
                        ? AttemptOutcome.Cancelled : timeout.IsCancellationRequested ? AttemptOutcome.TimedOut : AttemptOutcome.Failed;
                    // 超时优先于 HTTP 响应规则。HTTP 2xx 的失败来自响应校验，不能按成功处理。
                    httpStatus = (ex as HttpAttemptException)?.ResponseCode;
                    failureKind = outcome switch
                    {
                        AttemptOutcome.TimedOut => "timeout",
                        AttemptOutcome.Failed => ex switch
                        {
                            HttpAttemptException { TimedOut: true } or TimeoutException => "timeout",
                            HttpAttemptException { ResponseCode: >= 400 and < 500 } => "http4xx",
                            HttpAttemptException { ResponseCode: >= 500 and < 600 } => "http5xx",
                            HttpAttemptException { ResponseCode: >= 200 and < 300 } or SchedulerValidationException => "validation",
                            HttpAttemptException => "unknown",
                            _ => "handler"
                        },
                        _ => null
                    };
                    if (ex is HttpAttemptException http)
                    {
                        retryAfter = http.RetryAfter;
                        canRetry = http.Retry;
                        if (retryAfter > TimeSpan.FromSeconds(EffectiveRetry(e).MaxDelaySeconds))
                        {
                            // 下游要求的最短冷却超过本地最大值时不能提前重试。
                            canRetry = false;
                            item.Journal.Log("Retry-After 超过最大重试延迟，停止自动重试");
                        }
                        else if (retryAfter.HasValue)
                            item.Journal.Log($"下游要求至少等待 {Math.Ceiling(retryAfter.Value.TotalSeconds)} 秒");
                        item.Journal.Log(canRetry ? "HTTP 策略允许重试，仍受最大尝试次数限制" : "HTTP 策略禁止重试");
                    }
                    else if (e.Snapshot.HandlerKey == "http" && ex is SchedulerValidationException) canRetry = false;
                    // 只保存调用帧，不记录文件路径、参数值、内部异常的消息或 Exception.Data。
                    stackTrace = SafeStack(ex);
                    error = ex.GetType().Name + ": " + ExecutionRedaction.Text(ex.Message);
                    if (error.Length > 2000) error = error[..2000];
                    activity?.SetStatus(ActivityStatusCode.Error, outcome.ToString());
                    // 不直接打印业务 payload；异常消息本身仍可能含敏感数据，请处理器避免泄漏。
                    _log.LogWarning("Execution {ExecutionId} attempt {Attempt}: {Outcome}", e.Id, e.Attempt, outcome);
                }
                finally { SchedulerTelemetry.Duration.Record(_clock.GetElapsedTime(startStamp).TotalMilliseconds); }
                var trace = activity is { Recorded: true, IdFormat: ActivityIdFormat.W3C } ? activity.TraceId.ToHexString() : null;
                await _mailbox.Writer.WriteAsync(new Completed(item, outcome, error, Now, canRetry, failureKind, httpStatus, trace, stackTrace, retryAfter), stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (ChannelClosedException) { }
        catch (Exception ex)
        {
            // 不允许 Worker 无声退出导致并发槽永远占用。关闭邮箱使调度器停止。
            _log.LogCritical(ex, "Worker infrastructure failure");
            _mailbox.Writer.TryComplete(ex);
            throw;
        }
    }
    private static string? SafeStack(Exception error)
    {
        var frames = new StackTrace(error, false).GetFrames().Take(32).Select(frame => frame.GetMethod())
            .Where(method => method != null).Select(method => $"{method!.DeclaringType?.FullName}.{method.Name}");
        var value = ExecutionRedaction.Text(string.Join("\n", frames));
        return value.Length == 0 ? null : value[..Math.Min(4096, value.Length)];
    }

    private async Task CompleteAsync(Completed message)
    {
        var id = message.Item.Execution.Id;
        if (!_running.TryGetValue(id, out var slot) || !_active.TryGetValue(id, out var e)
            || e.Attempt != message.Item.Execution.Attempt) return;
        var outcome = e.CancelRequested ? AttemptOutcome.Cancelled : message.Outcome;
        var finished = message.At;
        slot.Journal.Log(outcome switch
        {
            AttemptOutcome.Succeeded => "执行成功",
            AttemptOutcome.Cancelled => "执行已取消",
            AttemptOutcome.TimedOut => "执行超时",
            _ => "执行失败，详情见异常摘要"
        }, outcome == AttemptOutcome.Succeeded ? "INFO" : "WARN");
        var result = e with
        {
            Version = e.Version + 1,
            Error = message.Error,
            NextRetryAtUtc = null,
            Attempts = e.Attempts.Add(new(e.Attempt, e.StartedAtUtc!.Value,
                finished, outcome, message.Error, slot.Journal.Snapshot())
                {
                    FailureKind = outcome == AttemptOutcome.Cancelled ? null : message.FailureKind,
                    HttpStatusCode = message.HttpStatusCode, EnqueuedAtUtc = e.EnqueuedAtUtc,
                    PlannedAtUtc = e.AttemptDueAtUtc, TraceId = message.TraceId, StackTrace = message.StackTrace
                })
        };
        switch (outcome)
        {
            case AttemptOutcome.Succeeded:
                result = result with { Status = ExecutionStatus.Succeeded, CompletedAtUtc = finished }; break;
            case AttemptOutcome.Cancelled:
                result = result with { Status = ExecutionStatus.Cancelled, CompletedAtUtc = finished }; break;
            default:
                var retry = EffectiveRetry(e);
                if (!message.CanRetry)
                    result = result with { Status = ExecutionStatus.Failed, CompletedAtUtc = finished };
                else if (e.Attempt >= retry.MaxAttempts)
                    result = result with
                    {
                        Status = retry.MaxAttempts == 1 ? ExecutionStatus.Failed : ExecutionStatus.DeadLetter,
                        CompletedAtUtc = finished
                    };
                else
                    result = result with
                    {
                        Status = ExecutionStatus.RetryWaiting,
                        StartedAtUtc = null,
                        NextRetryAtUtc = finished + GetRetryDelay(retry, e.Attempt, message.RetryAfter)
                    };
                break;
        }
        await FinishAsync(result, finished);
        _alerts.Observe(result, finished);
        _running.Remove(id);
        AccountWorker(e.Snapshot.Group, -1);
        ChangeCount(_runningByJob, e.JobId, -1);
        _ = DisposeSlotAsync(slot);
        MarkReady(e.JobId);
        SchedulerTelemetry.Finished.Add(1, new KeyValuePair<string, object?>("outcome", outcome.ToString()));
        _log.LogInformation("Execution {ExecutionId} ended attempt {Attempt}: {Status}", id, e.Attempt, result.Status);
    }
    private static TimeSpan GetRetryDelay(RetryPolicy retry, int attempt, TimeSpan? lowerBound)
    {
        var seconds = Math.Min(retry.MaxDelaySeconds, retry.InitialDelaySeconds * Math.Pow(2, Math.Min(attempt - 1, 30)));
        var jitter = 1 + (Random.Shared.NextDouble() * 2 - 1) * retry.JitterRatio;
        var delay = TimeSpan.FromSeconds(Math.Clamp(seconds * jitter, 0.1, retry.MaxDelaySeconds));
        return lowerBound > delay ? lowerBound.Value : delay;
    }
    private void RequestCancel(RunningSlot slot)
    {
        // CancelAsync 不在调度线程执行用户取消回调；不因不合作的任务阻塞整个调度器。
        slot.CancelTask ??= slot.Source.CancelAsync();
    }
    private async Task DisposeSlotAsync(RunningSlot slot)
    {
        try { if (slot.CancelTask is { } task) await task; }
        catch (Exception ex) { _log.LogWarning(ex, "Cancellation callback failed"); }
        finally { slot.Source.Dispose(); }
    }
}
