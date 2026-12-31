using System.Net.Http;
using Resilion.RateLimiting;

namespace Resilion.Http;

/// <summary>
/// Options for <c>AddStandardHedgingHandler</c> and
/// <see cref="HttpPipelineBuilderExtensions.AddStandardHedgingStrategies(PipelineBuilder{HttpResponseMessage}, Action{HttpStandardHedgingOptions})"/>.
/// </summary>
/// <remarks>
/// The resulting pipeline, outermost first, is
/// RateLimiter → <see cref="TotalRequestTimeout"/> → <see cref="Hedging"/> →
/// <see cref="CircuitBreaker"/> → <see cref="AttemptTimeout"/> — the standard shape with hedging
/// in place of retry, for latency-sensitive calls to idempotent endpoints.
/// <para>
/// There is no request-replay setting: hedged attempts can run concurrently and cannot share one
/// <c>HttpRequestMessage</c>, so this handler always clones per attempt, which means it always
/// buffers the request body in memory. Do not use it for large or streaming uploads. Composed
/// into <c>AddResilienceHandler</c> with <c>AddStandardHedgingStrategies</c>, the handler must
/// be added with <see cref="HttpRequestReplay.CloneRequest"/>, or building the pipeline throws.
/// </para>
/// <para>
/// All attempts target the same URI unless <see cref="RouteAttempt"/> sends them elsewhere.
/// </para>
/// <para>
/// The null-<c>ShouldHandle</c> substitution described on
/// <see cref="HttpStandardResilienceOptions"/> applies here too.
/// </para>
/// </remarks>
public sealed class HttpStandardHedgingOptions
{
    /// <inheritdoc cref="HttpStandardResilienceOptions.TimeProvider"/>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <inheritdoc cref="HttpStandardResilienceOptions.RateLimiter"/>
    public RateLimiterStrategyOptions? RateLimiter { get; set; }

    /// <summary>
    /// Gets or sets the total timeout across all hedged attempts. Defaults to 30 seconds.
    /// </summary>
    public TimeoutStrategyOptions TotalRequestTimeout { get; set; } =
        new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Gets or sets the hedging options. Defaults to 2 attempts with a 2 second delay, so a second
    /// request is issued only if the first has not answered in that time.
    /// </summary>
    public HedgingStrategyOptions<HttpResponseMessage> Hedging { get; set; } = new()
    {
        MaxHedgedAttempts = 2,
        HedgingDelay = TimeSpan.FromSeconds(2),
    };

    /// <inheritdoc cref="HttpStandardResilienceOptions.CircuitBreaker"/>
    public CircuitBreakerStrategyOptions<HttpResponseMessage> CircuitBreaker { get; set; } = new()
    {
        FailureRatioThreshold = 0.1,
        MinimumThroughput = 100,
        SamplingDuration = TimeSpan.FromSeconds(30),
        BreakDuration = TimeSpan.FromSeconds(5),
    };

    /// <inheritdoc cref="HttpStandardResilienceOptions.AttemptTimeout"/>
    public TimeoutStrategyOptions AttemptTimeout { get; set; } =
        new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// Gets or sets a function that chooses the URI for each attempt, or <see langword="null"/> to
    /// send every attempt to the original URI.
    /// </summary>
    /// <remarks>
    /// Called as each attempt begins, primary included, with the attempt's number and the caller's
    /// request. Return <see langword="null"/> to keep the original URI, an absolute URI to send
    /// the attempt there, or a relative one to resolve it against the original:
    /// <code>
    /// o.RouteAttempt = args => args.AttemptNumber == 0
    ///     ? null
    ///     : new UriBuilder(args.Request.RequestUri!) { Host = fallbackHost }.Uri;
    /// </code>
    /// Set the host as above rather than combining a base URI with the request's path: a path
    /// starting with <c>//</c> is read as a new host.
    /// <para>
    /// The number counts every attempt the handler sends for one call, so a retry composed around
    /// the hedging strategies continues the count rather than restarting it. Only the cloned
    /// request is changed; headers are copied as they are, including an explicit <c>Host</c>
    /// header.
    /// </para>
    /// <para>
    /// The circuit breaker is shared by all endpoints: failures on one count against all of them.
    /// A throwing function fails that attempt like any other exception.
    /// </para>
    /// </remarks>
    public Func<HttpRoutingArgs, Uri?>? RouteAttempt { get; set; }

    /// <summary>Validates the options, throwing if they cannot produce a sensible pipeline.</summary>
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(TimeProvider);
        ArgumentNullException.ThrowIfNull(TotalRequestTimeout);
        ArgumentNullException.ThrowIfNull(Hedging);
        ArgumentNullException.ThrowIfNull(CircuitBreaker);
        ArgumentNullException.ThrowIfNull(AttemptTimeout);

        if (AttemptTimeout.Timeout != System.Threading.Timeout.InfiniteTimeSpan
            && TotalRequestTimeout.Timeout != System.Threading.Timeout.InfiniteTimeSpan
            && AttemptTimeout.Timeout > TotalRequestTimeout.Timeout)
        {
            throw new InvalidOperationException(
                $"AttemptTimeout ({AttemptTimeout.Timeout}) is longer than TotalRequestTimeout " +
                $"({TotalRequestTimeout.Timeout}), so it can never fire.");
        }
    }
}
