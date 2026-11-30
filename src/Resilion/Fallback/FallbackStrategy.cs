using System.Diagnostics;

namespace Resilion;

/// <summary>
/// Typed fallback strategy — provides a substitute result when the operation fails.
/// </summary>
internal sealed class FallbackStrategy<TResult> : Strategy<TResult>
{
    /// <inheritdoc/>
    internal override bool MayInvokeCallbackConcurrently => false;

    /// <inheritdoc/>
    internal override bool PassesContextThrough => true;

    private readonly FallbackStrategyOptions<TResult> _options;

    internal FallbackStrategy(FallbackStrategyOptions<TResult> options)
    {
        _options = options;
    }

    protected internal override async ValueTask<Outcome<TResult>> ExecuteAsync(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        using var activity = StrategyActivity.Start("Fallback", context);

        var outcome = await callback(context).ConfigureAwait(context.ContinueOnCapturedContext);

        if (!_options.ShouldHandleOutcome(outcome))
        {
            StrategyActivity.SetOutcome(activity, outcome.IsSuccess ? "success" : "failure");
            return outcome;
        }

        ResilionTelemetry.FallbackActivations.Add(1, new(ResilionTelemetry.PipelineNameTag, context.PipelineName), new(ResilionTelemetry.OperationKeyTag, context.OperationKey));

        var fallbackCtx = new FallbackContext<TResult>(outcome, context);
        var fallbackResult = await _options.FallbackAction.ExecuteAsync(fallbackCtx).ConfigureAwait(false);

        if (_options.OnFallback is { } handler)
        {
            await handler(new OnFallbackEvent<TResult>(outcome, fallbackResult, context))
                .ConfigureAwait(false);
        }

        StrategyActivity.SetOutcome(activity, "fallback_applied");

        return Outcome<TResult>.FromResult(fallbackResult);
    }

    protected internal override Outcome<TResult> Execute(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        using var activity = StrategyActivity.Start("Fallback", context);

        var outcome = callback(context);

        if (!_options.ShouldHandleOutcome(outcome))
        {
            StrategyActivity.SetOutcome(activity, outcome.IsSuccess ? "success" : "failure");
            return outcome;
        }

        ResilionTelemetry.FallbackActivations.Add(1, new(ResilionTelemetry.PipelineNameTag, context.PipelineName), new(ResilionTelemetry.OperationKeyTag, context.OperationKey));

        var fallbackCtx = new FallbackContext<TResult>(outcome, context);
        var fallbackResult = _options.FallbackAction.Execute(fallbackCtx);

        if (_options.OnFallback is { } handler)
        {
            handler.InvokeSync(new OnFallbackEvent<TResult>(outcome, fallbackResult, context));
        }

        StrategyActivity.SetOutcome(activity, "fallback_applied");

        return Outcome<TResult>.FromResult(fallbackResult);
    }
}
