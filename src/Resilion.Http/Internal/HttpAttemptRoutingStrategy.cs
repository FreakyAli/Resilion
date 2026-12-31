namespace Resilion.Http.Internal;

/// <summary>
/// Puts <see cref="HttpStandardHedgingOptions.RouteAttempt"/> on the context so the HTTP handler
/// can retarget each attempt's cloned request.
/// </summary>
/// <remarks>
/// A strategy rather than a handler setting so that routing also works when the standard hedging
/// strategies are composed into <c>AddResilienceHandler</c>: the handler only ever sees the built
/// pipeline, never the options. It is added outermost, so the property is on the context before
/// hedging copies it into each attempt's context.
/// </remarks>
internal sealed class HttpAttemptRoutingStrategy : Strategy
{
    private readonly Func<HttpRoutingArgs, Uri?> _router;

    internal HttpAttemptRoutingStrategy(Func<HttpRoutingArgs, Uri?> router) => _router = router;

    /// <summary>Invokes the callback once, with the context it was given.</summary>
    internal override bool MayInvokeCallbackConcurrently => false;

    /// <inheritdoc cref="MayInvokeCallbackConcurrently"/>
    internal override bool PassesContextThrough => true;

    protected internal override ValueTask<Outcome<TResult>> ExecuteAsync<TResult>(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        context.Properties.Set(HttpResilienceKeys.AttemptRouter, _router);
        return callback(context);
    }

    protected internal override Outcome<TResult> Execute<TResult>(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        context.Properties.Set(HttpResilienceKeys.AttemptRouter, _router);
        return callback(context);
    }
}
