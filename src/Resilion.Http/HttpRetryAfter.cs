namespace Resilion.Http;

/// <summary>
/// Reads an HTTP <c>Retry-After</c> header as a retry delay.
/// </summary>
/// <remarks>
/// <see cref="GetDelay(RetryDelayGeneratorArgs{HttpResponseMessage})"/> is the standard handler's default
/// <see cref="RetryStrategyOptions{TResult}.DelayGenerator"/>, so a 429 or 503 that says how long
/// to wait is retried after that long instead of on blind exponential backoff. Assign it yourself
/// to get the same behaviour in a pipeline you build with <c>AddResilienceHandler</c>:
/// <code>
/// pb.AddRetry(new RetryStrategyOptions&lt;HttpResponseMessage&gt;
/// {
///     ShouldHandle = HttpResiliencePredicates.IsTransient,
///     DelayGenerator = HttpRetryAfter.GetDelay,
/// });
/// </code>
/// </remarks>
public static class HttpRetryAfter
{
    /// <summary>
    /// Returns the delay the response's <c>Retry-After</c> header asks for, or <c>null</c> — so
    /// the retry falls back to its configured <c>Delay</c> — when the outcome is an exception or
    /// the response carries no usable header.
    /// </summary>
    /// <param name="args">The retry's delay-generator arguments.</param>
    /// <returns>The requested delay, or <c>null</c>.</returns>
    public static TimeSpan? GetDelay(RetryDelayGeneratorArgs<HttpResponseMessage> args)
        => args.Outcome.TryGetResult(out var response) ? GetDelay(response) : null;

    /// <summary>
    /// Returns the delay a response's <c>Retry-After</c> header asks for, or <c>null</c> if it
    /// has none.
    /// </summary>
    /// <param name="response">The response, or <c>null</c>.</param>
    /// <returns>The requested delay, never negative, or <c>null</c>.</returns>
    /// <remarks>
    /// Both forms are supported. <c>Retry-After: 120</c> is a delay in seconds. An HTTP-date is an
    /// absolute time, and is measured against the response's own <c>Date</c> header when present
    /// so that clock skew between client and server cancels out; otherwise against the local UTC
    /// clock. A date already in the past yields <see cref="TimeSpan.Zero"/>.
    /// </remarks>
    public static TimeSpan? GetDelay(HttpResponseMessage? response)
    {
        if (response?.Headers.RetryAfter is not { } retryAfter)
        {
            return null;
        }

        if (retryAfter.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (retryAfter.Date is { } date)
        {
            var now = response.Headers.Date ?? DateTimeOffset.UtcNow;
            var wait = date - now;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }
}
