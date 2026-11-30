using System.Net.Http;
using Resilion.Http.Internal;

namespace Resilion.Http;

/// <summary>
/// Adds the standard HTTP resilience strategies to a pipeline you compose yourself, so you can
/// extend the standard pipeline — most often with chaos — without copying its defaults.
/// </summary>
/// <remarks>
/// These are the building blocks <c>AddStandardResilienceHandler</c> and
/// <c>AddStandardHedgingHandler</c> are themselves built from: the same strategies, in the same
/// order, with the same HTTP defaults (the transient predicate and, for retry, <c>Retry-After</c>)
/// and the same options validation. Use them inside <c>AddResilienceHandler</c>, and add anything
/// else before them (outer) or after them (inner):
/// <code>
/// services.AddHttpClient("api").AddResilienceHandler("chaos", b => b
///     .AddStandardResilienceStrategies(o => o.Retry = o.Retry with { MaxRetryAttempts = 5 })
///     .AddChaosOutcome(chaosOptions));   // chaos last, so it is innermost
/// </code>
/// <para>
/// Differences from the standard handler, all outside the pipeline itself:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <strong>Request replay</strong> is <c>AddResilienceHandler</c>'s <c>requestReplay</c>
/// argument. <see cref="HttpStandardResilienceOptions.RequestReplay"/> is seeded from it, and
/// changing it in the configure delegate throws rather than being silently ignored. The hedging
/// strategies require <see cref="HttpRequestReplay.CloneRequest"/> and throw otherwise.
/// </description></item>
/// <item><description>
/// <strong>Response disposal</strong> follows the pipeline you build, decided by
/// <see cref="Pipeline{TResult}.MayRunAttemptsConcurrently"/>. If its attempts cannot overlap — a
/// retry pipeline, say — a discarded response is disposed as soon as the next attempt begins,
/// as on the standard handler. If they can — parallel or latency hedging, or a custom strategy —
/// it is disposed when the request completes. Never leaked either way.
/// </description></item>
/// <item><description>
/// <strong>Pipeline name</strong>: the <c>pipeline.name</c> telemetry tag is
/// <c>"&lt;client&gt;/&lt;key&gt;"</c>, not <c>"&lt;client&gt;/standard"</c>.
/// </description></item>
/// </list>
/// <para>
/// The options' <c>TimeProvider</c> defaults to <see cref="PipelineBuilderBase.TimeProvider"/>,
/// which <c>AddResilienceHandler</c> seeds from the container, and applies to the standard
/// strategies only. To change the clock for the whole pipeline, including your own additions,
/// set the builder's <see cref="PipelineBuilderBase.TimeProvider"/> first.
/// </para>
/// <para>
/// There is no <see cref="IServiceProvider"/>-taking overload: use the
/// <c>AddResilienceHandler</c> overload that passes one, and capture it in the delegate.
/// </para>
/// </remarks>
public static class HttpPipelineBuilderExtensions
{
    /// <summary>
    /// Adds the standard resilience strategies, outermost first: rate limiter (off by default),
    /// total timeout, retry, circuit breaker, and per-attempt timeout.
    /// </summary>
    /// <param name="builder">The pipeline builder.</param>
    /// <returns>The builder, for chaining.</returns>
    public static PipelineBuilder<HttpResponseMessage> AddStandardResilienceStrategies(
        this PipelineBuilder<HttpResponseMessage> builder)
        => HttpPipelineFactory.AddStandard(builder, configure: null);

    /// <summary>
    /// Adds the standard resilience strategies, adjusting the defaults.
    /// </summary>
    /// <param name="builder">The pipeline builder.</param>
    /// <param name="configure">Adjusts the defaults.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="configure"/> leaves a required leg of the options null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <c>AttemptTimeout</c> is longer than <c>TotalRequestTimeout</c>; or the pipeline runs in an
    /// <c>AddResilienceHandler</c> handler and <paramref name="configure"/> changed
    /// <see cref="HttpStandardResilienceOptions.RequestReplay"/> from that handler's mode.
    /// </exception>
    public static PipelineBuilder<HttpResponseMessage> AddStandardResilienceStrategies(
        this PipelineBuilder<HttpResponseMessage> builder,
        Action<HttpStandardResilienceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return HttpPipelineFactory.AddStandard(builder, configure);
    }

    /// <summary>
    /// Adds the standard hedging strategies, outermost first: rate limiter (off by default),
    /// total timeout, hedging, circuit breaker, and per-attempt timeout.
    /// </summary>
    /// <param name="builder">The pipeline builder.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// The pipeline runs in an <c>AddResilienceHandler</c> handler whose request replay is not
    /// <see cref="HttpRequestReplay.CloneRequest"/>.
    /// </exception>
    public static PipelineBuilder<HttpResponseMessage> AddStandardHedgingStrategies(
        this PipelineBuilder<HttpResponseMessage> builder)
        => HttpPipelineFactory.AddHedging(builder, configure: null);

    /// <summary>
    /// Adds the standard hedging strategies, adjusting the defaults.
    /// </summary>
    /// <param name="builder">The pipeline builder.</param>
    /// <param name="configure">Adjusts the defaults.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="configure"/> leaves a required leg of the options null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <c>AttemptTimeout</c> is longer than <c>TotalRequestTimeout</c>; or the pipeline runs in an
    /// <c>AddResilienceHandler</c> handler whose request replay is not
    /// <see cref="HttpRequestReplay.CloneRequest"/>.
    /// </exception>
    public static PipelineBuilder<HttpResponseMessage> AddStandardHedgingStrategies(
        this PipelineBuilder<HttpResponseMessage> builder,
        Action<HttpStandardHedgingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return HttpPipelineFactory.AddHedging(builder, configure);
    }
}
