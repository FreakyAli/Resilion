using System.Runtime.CompilerServices;

namespace Resilion;

/// <summary>
/// What differs between the untyped and typed retry strategies. Everything else — the loop,
/// cancellation checks, telemetry, spans, delay waiting — lives once, in <see cref="RetryLoop"/>.
/// </summary>
/// <remarks>
/// Implemented only by structs, and <see cref="RetryLoop"/> constrains on <c>struct</c>, so the
/// JIT specializes the loop per policy: calls are direct, nothing is boxed, and no closure is
/// allocated. A delegate-parameterized loop would have added per-execution allocations to the
/// library's most-benchmarked path (future-plans #27).
/// </remarks>
internal interface IRetryPolicy<TResult>
{
    int MaxRetryAttempts { get; }

    /// <summary>True if <paramref name="outcome"/> should be retried.</summary>
    bool ShouldRetry(Outcome<TResult> outcome);

    /// <summary>
    /// The delay before retry number <paramref name="retryNumber"/>: the <c>DelayGenerator</c>'s
    /// answer for <paramref name="outcome"/> if it gives one, otherwise <c>Delay</c>'s; then clamped
    /// to <c>MaxDelay</c>.
    /// </summary>
    TimeSpan ComputeDelay(int retryNumber, Outcome<TResult> outcome, ResilienceContext context);

    /// <summary>Invokes <c>OnRetry</c>, if set. Returns a completed task when it is not.</summary>
    ValueTask OnRetryAsync(int retryNumber, TimeSpan delay, Outcome<TResult> outcome, ResilienceContext context);

    /// <summary>Invokes <c>OnRetry</c> to completion on the calling thread, if set.</summary>
    void OnRetry(int retryNumber, TimeSpan delay, Outcome<TResult> outcome, ResilienceContext context);
}

/// <summary>
/// The untyped strategy's policy: retries exceptions only, and reports the exception to
/// <c>OnRetry</c>.
/// </summary>
internal readonly struct UntypedRetryPolicy<TResult> : IRetryPolicy<TResult>
{
    private readonly RetryStrategyOptions _options;

    internal UntypedRetryPolicy(RetryStrategyOptions options) => _options = options;

    public int MaxRetryAttempts
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _options.MaxRetryAttempts;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ShouldRetry(Outcome<TResult> outcome)
        => !outcome.IsSuccess && _options.ShouldHandleException(outcome.Exception!);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeSpan ComputeDelay(int retryNumber, Outcome<TResult> outcome, ResilienceContext context)
        => RetryLoop.Resolve(
            _options.DelayGenerator?.Invoke(new RetryDelayGeneratorArgs(retryNumber, outcome.Exception!, context)),
            _options.Delay, retryNumber, _options.UseJitter, _options.MaxDelay);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask OnRetryAsync(int retryNumber, TimeSpan delay, Outcome<TResult> outcome, ResilienceContext context)
        => _options.OnRetry is { } handler
            ? handler(new RetryAttemptEvent(retryNumber, delay, outcome.Exception!, context))
            : default;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void OnRetry(int retryNumber, TimeSpan delay, Outcome<TResult> outcome, ResilienceContext context)
    {
        if (_options.OnRetry is { } handler)
        {
            handler.InvokeSync(new RetryAttemptEvent(retryNumber, delay, outcome.Exception!, context));
        }
    }
}

/// <summary>
/// The typed strategy's policy: retries on the full outcome (exception or result), and reports
/// the whole outcome to <c>OnRetry</c>.
/// </summary>
internal readonly struct TypedRetryPolicy<TResult> : IRetryPolicy<TResult>
{
    private readonly RetryStrategyOptions<TResult> _options;

    internal TypedRetryPolicy(RetryStrategyOptions<TResult> options) => _options = options;

    public int MaxRetryAttempts
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _options.MaxRetryAttempts;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ShouldRetry(Outcome<TResult> outcome) => _options.ShouldHandleOutcome(outcome);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeSpan ComputeDelay(int retryNumber, Outcome<TResult> outcome, ResilienceContext context)
        => RetryLoop.Resolve(
            _options.DelayGenerator?.Invoke(new RetryDelayGeneratorArgs<TResult>(retryNumber, outcome, context)),
            _options.Delay, retryNumber, _options.UseJitter, _options.MaxDelay);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask OnRetryAsync(int retryNumber, TimeSpan delay, Outcome<TResult> outcome, ResilienceContext context)
        => _options.OnRetry is { } handler
            ? handler(new RetryAttemptEvent<TResult>(retryNumber, delay, outcome, context))
            : default;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void OnRetry(int retryNumber, TimeSpan delay, Outcome<TResult> outcome, ResilienceContext context)
    {
        if (_options.OnRetry is { } handler)
        {
            handler.InvokeSync(new RetryAttemptEvent<TResult>(retryNumber, delay, outcome, context));
        }
    }
}

/// <summary>
/// The one retry loop, async and sync, shared by <see cref="RetryStrategy"/> and
/// <see cref="RetryStrategy{TResult}"/>. These used to be four independent copies.
/// </summary>
internal static class RetryLoop
{
    /// <summary>
    /// A generated delay wins over the configured <see cref="RetryDelay"/> and is not jittered —
    /// a server-specified wait should be honoured exactly. Either way <c>MaxDelay</c> caps the
    /// result, and a negative generated delay (a <c>Retry-After</c> date already in the past, say)
    /// means "retry now".
    /// </summary>
    internal static TimeSpan Resolve(
        TimeSpan? generated, RetryDelay delay, int retryNumber, bool useJitter, TimeSpan? maxDelay)
    {
        var value = generated is { } g
            ? (g < TimeSpan.Zero ? TimeSpan.Zero : g)
            : delay.ComputeDelay(retryNumber, useJitter);

        return maxDelay is { } max && value > max ? max : value;
    }

    internal static async ValueTask<Outcome<TResult>> ExecuteAsync<TResult, TPolicy>(
        TPolicy policy,
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context,
        TimeProvider timeProvider)
        where TPolicy : struct, IRetryPolicy<TResult>
    {
        using var activity = StrategyActivity.Start("Retry", context);

        if (policy.MaxRetryAttempts == 0)
        {
            return await callback(context).ConfigureAwait(context.ContinueOnCapturedContext);
        }

        Outcome<TResult> outcome = default;

        for (var attempt = 0; attempt <= policy.MaxRetryAttempts; attempt++)
        {
            // Check cancellation before each attempt.
            context.CancellationToken.ThrowIfCancellationRequested();

            outcome = await callback(context).ConfigureAwait(context.ContinueOnCapturedContext);

            if (!policy.ShouldRetry(outcome))
            {
                StrategyActivity.SetOutcome(activity, outcome.IsSuccess ? "success" : "failure");
                return outcome;
            }

            // Last attempt — don't wait, just return the failure.
            if (attempt == policy.MaxRetryAttempts)
            {
                break;
            }

            var retryNumber = attempt + 1;
            var delay = policy.ComputeDelay(retryNumber, outcome, context);

            RecordAttempt(context);

            await policy.OnRetryAsync(retryNumber, delay, outcome, context).ConfigureAwait(false);

            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, timeProvider, context.CancellationToken)
                    .ConfigureAwait(context.ContinueOnCapturedContext);
            }
        }

        StrategyActivity.SetOutcome(activity, "retry_exhausted");
        return outcome;
    }

    internal static Outcome<TResult> Execute<TResult, TPolicy>(
        TPolicy policy,
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context,
        TimeProvider timeProvider)
        where TPolicy : struct, IRetryPolicy<TResult>
    {
        using var activity = StrategyActivity.Start("Retry", context);

        if (policy.MaxRetryAttempts == 0)
        {
            return callback(context);
        }

        Outcome<TResult> outcome = default;

        for (var attempt = 0; attempt <= policy.MaxRetryAttempts; attempt++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            outcome = callback(context);

            if (!policy.ShouldRetry(outcome))
            {
                StrategyActivity.SetOutcome(activity, outcome.IsSuccess ? "success" : "failure");
                return outcome;
            }

            if (attempt == policy.MaxRetryAttempts)
            {
                break;
            }

            var retryNumber = attempt + 1;
            var delay = policy.ComputeDelay(retryNumber, outcome, context);

            RecordAttempt(context);

            policy.OnRetry(retryNumber, delay, outcome, context);

            if (delay > TimeSpan.Zero)
            {
                // Sync path: a cancellation-aware block, measured by the pipeline's TimeProvider so
                // a fake clock drives it exactly as it drives the async Task.Delay above.
                Internal.SyncDelay.Wait(timeProvider, delay, context.CancellationToken);
            }
        }

        StrategyActivity.SetOutcome(activity, "retry_exhausted");
        return outcome;
    }

    private static void RecordAttempt(ResilienceContext context)
        => ResilionTelemetry.RetryAttempts.Add(
            1,
            new(ResilionTelemetry.PipelineNameTag, context.PipelineName),
            new(ResilionTelemetry.OperationKeyTag, context.OperationKey));
}
