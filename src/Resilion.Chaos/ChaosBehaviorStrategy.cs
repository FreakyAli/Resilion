namespace Resilion.Chaos;

/// <summary>
/// Runs a configured payload before invoking the rest of the pipeline.
/// </summary>
internal sealed class ChaosBehaviorStrategy : Strategy
{
    /// <inheritdoc/>
    internal override bool MayInvokeCallbackConcurrently => false;

    /// <inheritdoc/>
    internal override bool PassesContextThrough => true;

    private const string StrategyName = "behavior";

    private readonly ChaosBehaviorStrategyOptions _options;

    internal ChaosBehaviorStrategy(ChaosBehaviorStrategyOptions options) => _options = options;

    protected internal override async ValueTask<Outcome<TResult>> ExecuteAsync<TResult>(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        if (ChaosDecision.ShouldInject(_options, context))
        {
            ChaosDecision.RecordInjection(StrategyName, context);

            // A behavior that throws is a fault the pipeline should see, so it is returned as a
            // failed outcome rather than thrown: strategies pass failures as data, and a thrown
            // exception would skip an outer retry entirely. Standalone, the pipeline rethrows it
            // via ThrowIfFailed, exactly as before.
            try
            {
                await _options.Behavior!(new ChaosGeneratorArgs(context)).ConfigureAwait(context.ContinueOnCapturedContext);
            }
            catch (Exception ex)
            {
                return Outcome<TResult>.FromException(ex);
            }

            // Outside the try on purpose: a failing event handler is a bug in the caller's
            // observer, not an injected fault, and must not be mistaken for one.
            if (_options.OnBehaviorInjected is { } handler)
            {
                await handler(new OnChaosBehaviorArgs(context)).ConfigureAwait(context.ContinueOnCapturedContext);
            }
        }

        return await callback(context).ConfigureAwait(context.ContinueOnCapturedContext);
    }

    protected internal override Outcome<TResult> Execute<TResult>(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        if (ChaosDecision.ShouldInject(_options, context))
        {
            ChaosDecision.RecordInjection(StrategyName, context);

            // InvokeSync, not Behavior.Invoke: the latter is the delegate's own Invoke, which
            // fires the payload and silently discards the returned ValueTask, so an async
            // behavior would never be awaited on this path. Failures become an outcome for the
            // same reason as on the async path.
            try
            {
                _options.Behavior!.InvokeSync(new ChaosGeneratorArgs(context));
            }
            catch (Exception ex)
            {
                return Outcome<TResult>.FromException(ex);
            }

            if (_options.OnBehaviorInjected is { } handler)
            {
                handler.InvokeSync(new OnChaosBehaviorArgs(context));
            }
        }

        return callback(context);
    }
}
