using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Resilion.Extensions.Configuration;

namespace Resilion.Http.Configuration;

/// <summary>Shared pieces of the two standard handlers' configuration binding.</summary>
internal static class HttpConfigurationMapping
{
    internal static CircuitBreakerStrategyOptions<HttpResponseMessage> Apply(
        CircuitBreakerStrategyOptions<HttpResponseMessage> options,
        CircuitBreakerStrategyConfiguration breaker)
        => options with
        {
            FailureRatioThreshold = breaker.FailureRatioThreshold,
            SamplingDuration = breaker.SamplingDuration,
            MinimumThroughput = breaker.MinimumThroughput,
            BreakDuration = breaker.BreakDuration,
        };

    /// <summary>
    /// Binds <paramref name="section"/> onto a fresh, HTTP-defaulted configuration. Called each time
    /// the options are built, so the section is read when the pipeline is, not at registration.
    /// </summary>
    internal static T Bind<T>(IConfiguration section)
        where T : new()
    {
        var configuration = new T();
        section.Bind(configuration);
        return configuration;
    }
}
