using System.Diagnostics;

namespace Resilion;

/// <summary>
/// Hedging strategy — races concurrent attempts and returns the first successful result.
/// All losing attempts are cancelled and awaited for proper resource cleanup.
/// </summary>
internal sealed class HedgingStrategy<TResult> : Strategy<TResult>
{
    /// <summary>
    /// Sequential hedging — one attempt at a time, the next only after the previous finished —
    /// never overlaps: a single attempt, or an infinite delay with no generator. Parallel and
    /// latency modes, and any generator (which can choose a finite delay per attempt), may.
    /// </summary>
    internal override bool MayInvokeCallbackConcurrently
        => _options.MaxHedgedAttempts > 1
            && (_options.HedgingDelayGenerator is not null
                || _options.HedgingDelay != System.Threading.Timeout.InfiniteTimeSpan);

    /// <summary>
    /// The synchronous path runs attempts one after another, so it refuses every configuration
    /// that is not sequential — even with a single attempt, where nothing would overlap.
    /// </summary>
    internal override bool RequiresAsyncExecution
        => _options.HedgingDelayGenerator is not null
            || _options.HedgingDelay != System.Threading.Timeout.InfiniteTimeSpan;

    /// <summary>
    /// Hedging invokes its callback with per-attempt contexts, which it prepares itself and on
    /// which it copies <see cref="ResilienceContext.ChainTerminal"/> — so it is safe for the
    /// pre-composed chain.
    /// </summary>
    internal override bool PassesContextThrough => true;

    private readonly HedgingStrategyOptions<TResult> _options;
    private readonly TimeProvider _timeProvider;

    internal HedgingStrategy(HedgingStrategyOptions<TResult> options, TimeProvider timeProvider)
    {
        _options = options;
        _timeProvider = timeProvider;
    }

    protected internal override async ValueTask<Outcome<TResult>> ExecuteAsync(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        using var activity = StrategyActivity.Start("Hedging", context);

        if (_options.MaxHedgedAttempts == 1)
        {
            // No hedging — just execute the primary.
            var result = await callback(context).ConfigureAwait(context.ContinueOnCapturedContext);
            StrategyActivity.SetOutcome(activity, result.IsSuccess ? "success" : "failure");
            return result;
        }

        var userToken = context.CancellationToken;
        var attempts = new List<Task<Outcome<TResult>>>(_options.MaxHedgedAttempts);
        var perAttemptCts = new List<CancellationTokenSource>(_options.MaxHedgedAttempts);

        try
        {
            // Launch primary attempt (attempt 0).
            LaunchAttempt(0, callback, context, userToken, attempts, perAttemptCts);

            for (var attemptIndex = 1; attemptIndex < _options.MaxHedgedAttempts; attemptIndex++)
            {
                // Resolved per attempt: the delay selects the mode, so a generator can make one
                // attempt sequential and the next parallel. See HedgingDelayGenerator's remarks.
                var hedgingDelay = ResolveHedgingDelay(attemptIndex, context);

                // Wait for the hedging delay, or for the primary/earlier attempt to complete.
                if (hedgingDelay == System.Threading.Timeout.InfiniteTimeSpan)
                {
                    // Sequential mode: wait for the current attempt to complete before launching next.
                    var completed = await attempts[^1].ConfigureAwait(false);
                    if (!_options.ShouldHandleOutcome(completed))
                    {
                        // No need for more attempts.
                        StrategyActivity.SetOutcome(activity, completed.IsSuccess ? "success" : "failure");
                        return completed;
                    }

                    // A handled failure, already judged: drop it so WaitForBestOutcome does not
                    // evaluate it again. Resilion.Http disposes a sequential attempt's response
                    // when the next one starts, so re-running ShouldHandle on it later would read
                    // a disposed response. The next attempt is launched below, so the list is never
                    // empty, and the last failure is still the final attempt's.
                    attempts.RemoveAt(attempts.Count - 1);
                }
                else if (hedgingDelay > TimeSpan.Zero)
                {
                    // Latency mode: wait for the delay, but also check if any attempt completes early.
                    var delayTask = Task.Delay(hedgingDelay, _timeProvider, userToken);
                    var whenAnyTask = Task.WhenAny(attempts);
                    var winner = await Task.WhenAny(whenAnyTask, delayTask).ConfigureAwait(false);

                    if (winner != delayTask)
                    {
                        // An attempt completed before the delay. The whenAnyTask has completed,
                        // revealing the first completed task from attempts. Await it to unwrap
                        // without calling WhenAny again (which would risk returning a different
                        // task if multiple completed between our WhenAny call and the second one).
                        var completedTask = await whenAnyTask.ConfigureAwait(false);
                        var completed = await completedTask.ConfigureAwait(false);
                        if (!_options.ShouldHandleOutcome(completed))
                        {
                            StrategyActivity.SetOutcome(activity, completed.IsSuccess ? "success" : "failure");
                            return completed;
                        }

                        // Task is a handled failure; remove it from the list so it doesn't
                        // immediately win WhenAny on the next iteration, bypassing the delay.
                        attempts.Remove(completedTask);
                    }
                }
                // Parallel mode (delay == 0): launch immediately, no waiting.

                TelemetryEmitter.Emit(ResilionTelemetry.HedgingAttempts, ResilienceEventSeverity.Warning, context);

                // Fire OnHedging event.
                if (_options.OnHedging is { } handler)
                {
                    await handler(new OnHedgingEvent<TResult>(attemptIndex, context))
                        .ConfigureAwait(false);
                }

                // Launch next hedged attempt.
                LaunchAttempt(attemptIndex, callback, context, userToken, attempts, perAttemptCts);
            }

            // All attempts launched. Wait for the first success or all to fail.
            var outcome = await WaitForBestOutcome(attempts, userToken).ConfigureAwait(false);
            StrategyActivity.SetOutcome(activity, outcome.IsSuccess ? "success" : "hedging_exhausted");
            return outcome;
        }
        finally
        {
            // Cancel all remaining in-flight attempts.
            foreach (var cts in perAttemptCts)
            {
                try
                {
                    cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed — fine.
                }
            }

            // Await all tasks to ensure resource cleanup (connections, streams, etc.).
            // Use a shared bounded deadline to prevent indefinite hangs on non-cooperative tasks.
            var cleanupTimeout = TimeSpan.FromSeconds(5);
            var cleanupStart = _timeProvider.GetTimestamp();
            foreach (var task in attempts)
            {
                try
                {
                    var elapsed = _timeProvider.GetElapsedTime(cleanupStart);
                    var remaining = cleanupTimeout - elapsed;
                    if (remaining <= TimeSpan.Zero)
                    {
                        break; // Deadline expired; stop waiting.
                    }

                    await Task.WhenAny(task, Task.Delay(remaining)).ConfigureAwait(false);
                }
                catch
                {
                    // Swallow — we've already got our result or failure.
                }
            }

            // Dispose all CTS instances.
            foreach (var cts in perAttemptCts)
            {
                cts.Dispose();
            }
        }
    }

    protected internal override Outcome<TResult> Execute(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        // Hedging's entire value proposition is running attempts concurrently. The sync path
        // can only ever run sequentially — silently degrading parallel/latency hedging to
        // sequential would give the caller zero indication their hedging isn't actually hedging.
        if (RequiresAsyncExecution)
        {
            throw new InvalidOperationException(
                "Parallel and latency hedging modes require async execution, and a " +
                "HedgingDelayGenerator cannot be evaluated on the synchronous path. Use " +
                "ExecuteAsync(), or set HedgingDelay to Timeout.InfiniteTimeSpan with no " +
                "generator for sequential mode.");
        }

        using var activity = StrategyActivity.Start("Hedging", context);

        // Sequential mode: execute sequentially (equivalent to InfiniteTimeSpan mode).
        Outcome<TResult> lastOutcome = default;

        for (var attemptIndex = 0; attemptIndex < _options.MaxHedgedAttempts; attemptIndex++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            var action = ResolveAction(attemptIndex, callback, context);

            // Create per-attempt context copy to avoid stale state from previous attempts.
            // Matches async path behavior (ResilienceContextPool.Shared.Rent + CopyFrom).
            var attemptContext = ResilienceContextPool.Shared.Rent(context.CancellationToken);
            attemptContext.OperationKey = context.OperationKey;
            attemptContext.PipelineName = context.PipelineName;
            attemptContext.Telemetry = context.Telemetry;
            attemptContext.ContinueOnCapturedContext = context.ContinueOnCapturedContext;
            attemptContext.ChainTerminal = context.ChainTerminal;
            attemptContext.Properties.CopyFrom(context.Properties);
            try
            {
                lastOutcome = action(attemptContext);
            }
            finally
            {
                ResilienceContextPool.Shared.Return(attemptContext);
            }

            if (!_options.ShouldHandleOutcome(lastOutcome))
            {
                StrategyActivity.SetOutcome(activity, lastOutcome.IsSuccess ? "success" : "failure");
                return lastOutcome;
            }

            if (attemptIndex < _options.MaxHedgedAttempts - 1)
            {
                // Mirror the async path: count the hedge launch regardless of whether an
                // OnHedging handler is registered, so the counter and the event never disagree.
                TelemetryEmitter.Emit(ResilionTelemetry.HedgingAttempts, ResilienceEventSeverity.Warning, context);

                if (_options.OnHedging is { } handler)
                {
                    handler.InvokeSync(new OnHedgingEvent<TResult>(attemptIndex + 1, context));
                }
            }
        }

        StrategyActivity.SetOutcome(activity, "hedging_exhausted");
        return lastOutcome;
    }

    /// <summary>
    /// Resolves the delay before launching <paramref name="attemptIndex"/>, preferring the
    /// generator over the static value. A negative result other than <c>InfiniteTimeSpan</c> is
    /// clamped to zero rather than throwing mid-execution.
    /// </summary>
    private TimeSpan ResolveHedgingDelay(int attemptIndex, ResilienceContext context)
    {
        if (_options.HedgingDelayGenerator is null)
        {
            return _options.HedgingDelay;
        }

        var delay = _options.HedgingDelayGenerator(
            new HedgingDelayGeneratorArgs(attemptIndex, context));

        if (delay == System.Threading.Timeout.InfiniteTimeSpan)
        {
            return delay;
        }

        return delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
    }

    private void LaunchAttempt(
        int attemptIndex,
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context,
        CancellationToken userToken,
        List<Task<Outcome<TResult>>> attempts,
        List<CancellationTokenSource> perAttemptCts)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(userToken);
        perAttemptCts.Add(cts);

        var action = ResolveAsyncAction(attemptIndex, callback, context);
        var token = cts.Token;

        var task = Task.Run(async () =>
        {
            try
            {
                return await action(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested && !userToken.IsCancellationRequested)
            {
                // Cancelled by hedging strategy (not by user) — treat as a handled failure.
                return Outcome<TResult>.FromException(new OperationCanceledException("Hedging attempt was cancelled."));
            }
        }, userToken);

        attempts.Add(task);
    }

    private Func<CancellationToken, ValueTask<Outcome<TResult>>> ResolveAsyncAction(
        int attemptIndex,
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        if (_options.ActionGenerator is not null)
        {
            var customAction = _options.ActionGenerator(new HedgingActionContext(attemptIndex));
            if (customAction is not null)
            {
                return async ct =>
                {
                    try
                    {
                        var result = await customAction(ct).ConfigureAwait(false);
                        return Outcome<TResult>.FromResult(result);
                    }
                    catch (Exception ex)
                    {
                        return Outcome<TResult>.FromException(ex);
                    }
                };
            }
        }

        // Default: re-execute the original callback, on a copy of the context taken NOW, on the
        // strategy's own thread. The attempt starts later on the pool, and reading the parent
        // from there would race an OnHedging handler writing its Properties — or, if the attempt
        // only starts after the strategy returned (the cleanup wait is bounded), read a parent
        // already back in the pool and reused by another execution, ChainTerminal included. An
        // attempt that never starts never returns its copy; the pool just allocates another.
        var attemptContext = ResilienceContextPool.Shared.Rent();
        attemptContext.OperationKey = context.OperationKey;
        attemptContext.PipelineName = context.PipelineName;
        attemptContext.Telemetry = context.Telemetry;
        attemptContext.ContinueOnCapturedContext = context.ContinueOnCapturedContext;
        attemptContext.ChainTerminal = context.ChainTerminal;
        attemptContext.Properties.CopyFrom(context.Properties);
        return async ct =>
        {
            attemptContext.CancellationToken = ct;
            try
            {
                return await callback(attemptContext).ConfigureAwait(false);
            }
            finally
            {
                ResilienceContextPool.Shared.Return(attemptContext);
            }
        };
    }

    private Func<ResilienceContext, Outcome<TResult>> ResolveAction(
        int attemptIndex,
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        if (_options.ActionGenerator is not null)
        {
            var customAction = _options.ActionGenerator(new HedgingActionContext(attemptIndex));
            if (customAction is not null)
            {
                return ctx =>
                {
                    try
                    {
                        // Wrap async call with Task.Run to escape SynchronizationContext,
                        // preventing deadlock when ActionGenerator returns async action.
                        var result = Task.Run(
                            () => customAction(ctx.CancellationToken).AsTask(),
                            ctx.CancellationToken)
                            .GetAwaiter()
                            .GetResult();
                        return Outcome<TResult>.FromResult(result);
                    }
                    catch (Exception ex)
                    {
                        return Outcome<TResult>.FromException(ex);
                    }
                };
            }
        }

        return callback;
    }

    private async Task<Outcome<TResult>> WaitForBestOutcome(
        List<Task<Outcome<TResult>>> attempts,
        CancellationToken userToken)
    {
        var remaining = new List<Task<Outcome<TResult>>>(attempts);
        Outcome<TResult> lastFailure = default;

        while (remaining.Count > 0)
        {
            userToken.ThrowIfCancellationRequested();

            var completed = await Task.WhenAny(remaining).ConfigureAwait(false);
            remaining.Remove(completed);

            var outcome = await completed.ConfigureAwait(false);

            if (!_options.ShouldHandleOutcome(outcome))
            {
                return outcome;
            }

            // Track the last failure in case all attempts fail.
            lastFailure = outcome;
        }

        // All attempts failed — return the last failure outcome.
        return lastFailure;
    }
}
