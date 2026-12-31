using Resilion.Extensions.Configuration;

namespace Resilion.Http.Configuration;

/// <summary>
/// A bindable description of <see cref="HttpStandardResilienceOptions"/>.
/// </summary>
/// <remarks>
/// Every default below is the HTTP default, not the generic strategy default, so a section that
/// sets only <c>Retry:MaxRetryAttempts</c> keeps the 2 second backoff and the 10% circuit breaker.
/// <para>
/// <see cref="ApplyTo"/> copies values onto the existing options with <c>with</c> expressions, so
/// delegates survive: a null <c>ShouldHandle</c> still becomes
/// <see cref="HttpResiliencePredicates.IsTransient"/> and a null <c>DelayGenerator</c> still reads
/// <c>Retry-After</c>. A section set to <see langword="null"/> leaves that leg of the options
/// untouched.
/// </para>
/// <para>
/// <c>TimeProvider</c> and <c>RateLimiter</c> are absent: both are objects, not configuration
/// values. Set them in the <c>configure</c> delegate.
/// </para>
/// </remarks>
public sealed class HttpStandardResilienceConfiguration
{
    /// <summary>Gets or sets the total timeout across all retries. Defaults to 30 seconds.</summary>
    public TimeoutStrategyConfiguration? TotalRequestTimeout { get; set; } =
        new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Gets or sets the retry leg. Defaults to 3 retries with jittered exponential backoff from
    /// 2 seconds.
    /// </summary>
    public RetryStrategyConfiguration? Retry { get; set; } = new()
    {
        MaxRetryAttempts = 3,
        UseJitter = true,
        Delay = new() { Kind = RetryDelayKind.Exponential, BaseDelay = TimeSpan.FromSeconds(2) },
    };

    /// <summary>
    /// Gets or sets the circuit breaker leg. Defaults to a 10% failure ratio over 30 seconds with a
    /// minimum throughput of 100, breaking for 5 seconds.
    /// </summary>
    public CircuitBreakerStrategyConfiguration? CircuitBreaker { get; set; } = new()
    {
        FailureRatioThreshold = 0.1,
        MinimumThroughput = 100,
        SamplingDuration = TimeSpan.FromSeconds(30),
        BreakDuration = TimeSpan.FromSeconds(5),
    };

    /// <summary>Gets or sets the per-attempt timeout. Defaults to 10 seconds.</summary>
    public TimeoutStrategyConfiguration? AttemptTimeout { get; set; } =
        new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// Gets or sets whether each attempt sends the caller's request or a clone. Defaults to
    /// <see cref="HttpRequestReplay.ReuseRequest"/>. Binds from the member name.
    /// </summary>
    public HttpRequestReplay RequestReplay { get; set; } = HttpRequestReplay.ReuseRequest;

    /// <summary>
    /// Copies this description onto <paramref name="options"/>, keeping every delegate and object
    /// it already holds.
    /// </summary>
    /// <param name="options">The options to update.</param>
    public void ApplyTo(HttpStandardResilienceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (TotalRequestTimeout is { } total)
        {
            options.TotalRequestTimeout = options.TotalRequestTimeout with { Timeout = total.Timeout };
        }

        if (Retry is { } retry)
        {
            options.Retry = options.Retry with
            {
                MaxRetryAttempts = retry.MaxRetryAttempts,
                UseJitter = retry.UseJitter,
                MaxDelay = retry.MaxDelay,
                Delay = retry.Delay?.ToRetryDelay() ?? options.Retry.Delay,
            };
        }

        if (CircuitBreaker is { } breaker)
        {
            options.CircuitBreaker = HttpConfigurationMapping.Apply(options.CircuitBreaker, breaker);
        }

        if (AttemptTimeout is { } attempt)
        {
            options.AttemptTimeout = options.AttemptTimeout with { Timeout = attempt.Timeout };
        }

        options.RequestReplay = RequestReplay;
    }
}
