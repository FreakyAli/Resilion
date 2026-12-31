using System.Diagnostics;

namespace Resilion;

/// <summary>
/// Resilience strategy that enforces a time limit on operations using cooperative cancellation.
/// </summary>
internal sealed class TimeoutStrategy : Strategy
{
    /// <inheritdoc/>
    internal override bool MayInvokeCallbackConcurrently => false;

    /// <inheritdoc/>
    internal override bool PassesContextThrough => true;

    private readonly TimeoutStrategyOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly TimeoutSlotPool _pool;

    internal TimeoutStrategy(TimeoutStrategyOptions options, TimeProvider timeProvider)
    {
        _options = options;
        _timeProvider = timeProvider;
        _pool = new TimeoutSlotPool(timeProvider);
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _pool.Dispose();
        base.Dispose();
    }

    protected internal override async ValueTask<Outcome<TResult>> ExecuteAsync<TResult>(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        using var activity = StrategyActivity.Start("Timeout", context);

        var timeout = ResolveTimeout(context);

        if (timeout == System.Threading.Timeout.InfiniteTimeSpan)
        {
            StrategyActivity.SetOutcome(activity, "no_timeout");
            return await callback(context).ConfigureAwait(context.ContinueOnCapturedContext);
        }

        var previousToken = context.CancellationToken;
        var slot = _pool.Rent();

        CancellationTokenRegistration userRegistration = default;
        try
        {
            // A token already cancelled is recorded as the caller's cancellation while arming,
            // before any timer callback can claim the slot, however short the timeout.
            slot.MarkArmed(timeout, previousToken.IsCancellationRequested);

            // Only pay for the registration when the caller's token can actually be cancelled. For
            // a default CancellationToken — the common case — nothing but the timer can cancel the
            // slot's token, so the cause is unambiguous without it. Registered after arming and
            // before the timer starts. Arming, registration and the timer all run inside the try, so
            // one that throws — a custom TimeProvider's, say — still releases the registration and
            // the slot.
            if (previousToken.CanBeCanceled)
            {
                userRegistration = previousToken.Register(
                    static state => ((TimeoutSlot)state!).CancelByUser(),
                    slot,
                    useSynchronizationContext: false);
            }

            slot.StartTimer();

            context.CancellationToken = slot.Token;

            // Only the callback runs inside the catch. Timeout handling runs after it, so an
            // OperationCanceledException from an OnTimeout handler or a telemetry listener
            // propagates instead of being taken for a second timeout.
            Outcome<TResult> outcome;
            OperationCanceledException? timedOut = null;
            try
            {
                outcome = await callback(context).ConfigureAwait(context.ContinueOnCapturedContext);
                if (outcome.Exception is OperationCanceledException oce && WasCancelledByTimeout(slot))
                {
                    timedOut = oce;
                }
            }
            catch (OperationCanceledException oce) when (WasCancelledByTimeout(slot))
            {
                outcome = default;
                timedOut = oce;
            }

            if (timedOut is not null)
            {
                var elapsed = _timeProvider.GetElapsedTime(slot.ArmedAt);
                var result = await HandleTimeout<TResult>(context, timeout, elapsed, timedOut).ConfigureAwait(false);
                StrategyActivity.SetOutcome(activity, "timeout");
                return result;
            }

            StrategyActivity.SetOutcome(activity, outcome.IsSuccess ? "success" : "failure");
            return outcome;
        }
        finally
        {
            context.CancellationToken = previousToken;

            // Waits for a caller-cancellation callback already running, so the slot's state is
            // final before the pool decides whether it can be reused.
            userRegistration.Dispose();
            _pool.Return(slot);
        }
    }

    protected internal override Outcome<TResult> Execute<TResult>(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        using var activity = StrategyActivity.Start("Timeout", context);

        var timeout = ResolveTimeout(context);

        if (timeout == System.Threading.Timeout.InfiniteTimeSpan)
        {
            StrategyActivity.SetOutcome(activity, "no_timeout");
            return callback(context);
        }

        var previousToken = context.CancellationToken;
        var slot = _pool.Rent();

        CancellationTokenRegistration userRegistration = default;
        try
        {
            // A token already cancelled is recorded as the caller's cancellation while arming,
            // before any timer callback can claim the slot, however short the timeout.
            slot.MarkArmed(timeout, previousToken.IsCancellationRequested);

            // Only pay for the registration when the caller's token can actually be cancelled. For
            // a default CancellationToken — the common case — nothing but the timer can cancel the
            // slot's token, so the cause is unambiguous without it. Registered after arming and
            // before the timer starts. Arming, registration and the timer all run inside the try, so
            // one that throws — a custom TimeProvider's, say — still releases the registration and
            // the slot.
            if (previousToken.CanBeCanceled)
            {
                userRegistration = previousToken.Register(
                    static state => ((TimeoutSlot)state!).CancelByUser(),
                    slot,
                    useSynchronizationContext: false);
            }

            slot.StartTimer();

            context.CancellationToken = slot.Token;

            // Only the callback runs inside the catch; see the async path.
            Outcome<TResult> outcome;
            OperationCanceledException? timedOut = null;
            try
            {
                outcome = callback(context);
                if (outcome.Exception is OperationCanceledException oce && WasCancelledByTimeout(slot))
                {
                    timedOut = oce;
                }
            }
            catch (OperationCanceledException oce) when (WasCancelledByTimeout(slot))
            {
                outcome = default;
                timedOut = oce;
            }

            if (timedOut is not null)
            {
                var elapsed = _timeProvider.GetElapsedTime(slot.ArmedAt);
                HandleTimeoutSync(context, timeout, elapsed);
                StrategyActivity.SetOutcome(activity, "timeout");
                return Outcome<TResult>.FromException(
                    new TimeoutRejectedException(timeout, elapsed, timedOut));
            }

            StrategyActivity.SetOutcome(activity, outcome.IsSuccess ? "success" : "failure");
            return outcome;
        }
        finally
        {
            context.CancellationToken = previousToken;

            // Waits for a caller-cancellation callback already running, so the slot's state is
            // final before the pool decides whether it can be reused.
            userRegistration.Dispose();
            _pool.Return(slot);
        }
    }

    /// <summary>
    /// The longest duration a timer accepts: <c>uint.MaxValue - 1</c> milliseconds, about 49.7 days.
    /// </summary>
    private static readonly TimeSpan MaxTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private TimeSpan ResolveTimeout(ResilienceContext context)
    {
        if (_options.TimeoutGenerator is not null)
        {
            // Checked before a slot is rented or armed: a timer would reject a longer duration
            // only once armed. A timeout that long cannot fire in practice, so it means none.
            var generated = _options.TimeoutGenerator(new TimeoutGeneratorArgs(context));
            return generated > MaxTimerDuration ? System.Threading.Timeout.InfiniteTimeSpan : generated;
        }

        return _options.Timeout;
    }

    /// <summary>
    /// Determines whether the cancellation was caused by our timeout rather than the caller's
    /// token: a single read of the cause the slot recorded, by compare-and-swap, before it
    /// cancelled. A later cancellation from the other source cannot change the answer.
    /// </summary>
    private static bool WasCancelledByTimeout(TimeoutSlot slot) => slot.WasTimeout;

    /// <summary>
    /// Handles timeout on the async path. Preserves the original OCE as inner exception.
    /// </summary>
    private async ValueTask<Outcome<TResult>> HandleTimeout<TResult>(
        ResilienceContext context,
        TimeSpan timeout,
        TimeSpan elapsed,
        Exception originalException)
    {
        TelemetryEmitter.Emit(ResilionTelemetry.TimeoutExpirations, ResilienceEventSeverity.Error, context);

        if (_options.OnTimeout is { } handler)
        {
            await handler(new OnTimeoutArgs(context, timeout, elapsed)).ConfigureAwait(false);
        }

        return Outcome<TResult>.FromException(
            new TimeoutRejectedException(timeout, elapsed, originalException));
    }

    private void HandleTimeoutSync(
        ResilienceContext context,
        TimeSpan timeout,
        TimeSpan elapsed)
    {
        TelemetryEmitter.Emit(ResilionTelemetry.TimeoutExpirations, ResilienceEventSeverity.Error, context);

        if (_options.OnTimeout is { } handler)
        {
            handler.InvokeSync(new OnTimeoutArgs(context, timeout, elapsed));
        }
    }
}
