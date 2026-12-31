using Resilion.Extensions.Configuration;

namespace Resilion.Http.Configuration;

/// <summary>
/// A bindable description of <see cref="HttpStandardHedgingOptions"/>.
/// </summary>
/// <remarks>
/// Defaults are the HTTP defaults, and <see cref="ApplyTo"/> keeps every delegate already on the
/// options, as described on <see cref="HttpStandardResilienceConfiguration"/>. There is no
/// <c>RequestReplay</c>: the hedging handler always clones the request.
/// </remarks>
public sealed class HttpStandardHedgingConfiguration
{
    /// <summary>Gets or sets the total timeout across all hedged attempts. Defaults to 30 seconds.</summary>
    public TimeoutStrategyConfiguration? TotalRequestTimeout { get; set; } =
        new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>
    /// Gets or sets the hedging leg. Defaults to 2 attempts with a 2 second delay.
    /// </summary>
    public HedgingStrategyConfiguration? Hedging { get; set; } = new()
    {
        MaxHedgedAttempts = 2,
        HedgingDelay = TimeSpan.FromSeconds(2),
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
    /// Copies this description onto <paramref name="options"/>, keeping every delegate and object
    /// it already holds.
    /// </summary>
    /// <param name="options">The options to update.</param>
    public void ApplyTo(HttpStandardHedgingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (TotalRequestTimeout is { } total)
        {
            options.TotalRequestTimeout = options.TotalRequestTimeout with { Timeout = total.Timeout };
        }

        if (Hedging is { } hedging)
        {
            options.Hedging = options.Hedging with
            {
                MaxHedgedAttempts = hedging.MaxHedgedAttempts,
                HedgingDelay = hedging.HedgingDelay,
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
    }
}
