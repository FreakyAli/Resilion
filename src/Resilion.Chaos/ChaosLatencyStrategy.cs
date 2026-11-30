namespace Resilion.Chaos;

/// <summary>
/// Delays before invoking the rest of the pipeline.
/// </summary>
internal sealed class ChaosLatencyStrategy : Strategy
{
    /// <inheritdoc/>
    internal override bool MayInvokeCallbackConcurrently => false;

    /// <inheritdoc/>
    internal override bool PassesContextThrough => true;

    private const string StrategyName = "latency";

    private readonly ChaosLatencyStrategyOptions _options;
    private readonly TimeProvider _timeProvider;

    internal ChaosLatencyStrategy(ChaosLatencyStrategyOptions options, TimeProvider timeProvider)
    {
        _options = options;
        _timeProvider = timeProvider;
    }

    protected internal override async ValueTask<Outcome<TResult>> ExecuteAsync<TResult>(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        if (TryResolveLatency(context, out var latency))
        {
            ChaosDecision.RecordInjection(StrategyName, context);

            if (_options.OnLatencyInjected is { } handler)
            {
                await handler(new OnChaosLatencyArgs(context, latency)).ConfigureAwait(context.ContinueOnCapturedContext);
            }

            // Through the builder's TimeProvider, so FakeTimeProvider drives this in tests.
            await Task.Delay(latency, _timeProvider, context.CancellationToken).ConfigureAwait(context.ContinueOnCapturedContext);
        }

        return await callback(context).ConfigureAwait(context.ContinueOnCapturedContext);
    }

    protected internal override Outcome<TResult> Execute<TResult>(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        if (TryResolveLatency(context, out var latency))
        {
            ChaosDecision.RecordInjection(StrategyName, context);

            if (_options.OnLatencyInjected is { } handler)
            {
                handler.InvokeSync(new OnChaosLatencyArgs(context, latency));
            }

            // Cancellation-aware block measured by _timeProvider, matching the synchronous retry
            // delay, so a FakeTimeProvider drives this exactly as it drives ExecuteAsync.
            Resilion.Internal.SyncDelay.Wait(_timeProvider, latency, context.CancellationToken);
        }

        return callback(context);
    }

    private bool TryResolveLatency(ResilienceContext context, out TimeSpan latency)
    {
        latency = default;

        if (!ChaosDecision.ShouldInject(_options, context))
        {
            return false;
        }

        var resolved = _options.LatencyGenerator is { } generator
            ? generator(new ChaosGeneratorArgs(context))
            : _options.Latency;

        latency = resolved < TimeSpan.Zero ? TimeSpan.Zero : resolved;
        return true;
    }
}
