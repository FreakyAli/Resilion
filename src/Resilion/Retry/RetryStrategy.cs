namespace Resilion;

/// <summary>
/// Non-generic retry strategy — retries on exceptions only.
/// </summary>
/// <remarks>The loop itself is shared with the typed strategy; see <see cref="RetryLoop"/>.</remarks>
internal sealed class RetryStrategy : Strategy
{
    /// <inheritdoc/>
    internal override bool MayInvokeCallbackConcurrently => false;

    /// <inheritdoc/>
    internal override bool PassesContextThrough => true;

    private readonly RetryStrategyOptions _options;
    private readonly TimeProvider _timeProvider;

    internal RetryStrategy(RetryStrategyOptions options, TimeProvider timeProvider)
    {
        _options = options;
        _timeProvider = timeProvider;
    }

    protected internal override ValueTask<Outcome<TResult>> ExecuteAsync<TResult>(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
        => RetryLoop.ExecuteAsync(new UntypedRetryPolicy<TResult>(_options), callback, context, _timeProvider);

    protected internal override Outcome<TResult> Execute<TResult>(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
        => RetryLoop.Execute(new UntypedRetryPolicy<TResult>(_options), callback, context, _timeProvider);
}

/// <summary>
/// Generic retry strategy — retries on exceptions and/or result values.
/// </summary>
/// <remarks>The loop itself is shared with the non-generic strategy; see <see cref="RetryLoop"/>.</remarks>
internal sealed class RetryStrategy<TResult> : Strategy<TResult>
{
    /// <inheritdoc/>
    internal override bool MayInvokeCallbackConcurrently => false;

    /// <inheritdoc/>
    internal override bool PassesContextThrough => true;

    private readonly RetryStrategyOptions<TResult> _options;
    private readonly TimeProvider _timeProvider;

    internal RetryStrategy(RetryStrategyOptions<TResult> options, TimeProvider timeProvider)
    {
        _options = options;
        _timeProvider = timeProvider;
    }

    protected internal override ValueTask<Outcome<TResult>> ExecuteAsync(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
        => RetryLoop.ExecuteAsync(new TypedRetryPolicy<TResult>(_options), callback, context, _timeProvider);

    protected internal override Outcome<TResult> Execute(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
        => RetryLoop.Execute(new TypedRetryPolicy<TResult>(_options), callback, context, _timeProvider);
}
