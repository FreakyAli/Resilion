using System.Net.Http;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Resilion.RateLimiting;

namespace Resilion.Http.Internal;

/// <summary>
/// Builds the HTTP resilience pipelines from their options.
/// </summary>
internal static class HttpPipelineFactory
{
    /// <summary>
    /// The request-replay mode of the <c>AddResilienceHandler</c> handler whose pipeline is being
    /// configured right now, keyed by its builder.
    /// </summary>
    /// <remarks>
    /// Lets <see cref="AddStandard"/> and <see cref="AddHedging"/> see the handler's replay mode
    /// when they are composed into a caller-built pipeline. That mode is fixed by
    /// <c>AddResilienceHandler</c>'s <c>requestReplay</c> argument, so without this a
    /// <see cref="HttpStandardResilienceOptions.RequestReplay"/> set on the composable path would be
    /// silently ignored, and the standard hedging strategies could be composed into a handler that
    /// sends one request instance from overlapping attempts. A weak table, because
    /// <see cref="PipelineBuilder{TResult}"/> has no slot for extension state; the entry is removed
    /// when configuration ends, and the weak key covers a configure delegate that throws.
    /// <para>
    /// Absent for the standard handlers (they own their replay mode) and for a pipeline built
    /// outside any HTTP handler, where there is no replay to check.
    /// </para>
    /// </remarks>
    private static readonly ConditionalWeakTable<PipelineBuilder<HttpResponseMessage>, StrongBox<HttpRequestReplay>>
        HandlerReplay = new();

    /// <summary>
    /// Configures the standard pipeline: RateLimiter → TotalRequestTimeout → Retry →
    /// CircuitBreaker → AttemptTimeout.
    /// </summary>
    /// <remarks>
    /// Runs inside the registry's lazy factory, so the caller's <paramref name="configure"/>
    /// delegate is invoked once, on first use of the client, not at registration time.
    /// <para>
    /// Deliberately nothing but the time-provider seed <see cref="ConfigureCustom"/> also applies,
    /// followed by the public <c>AddStandardResilienceStrategies</c>: the standard handler and the
    /// composable path share one implementation, so they cannot drift.
    /// </para>
    /// </remarks>
    internal static void ConfigureStandard(
        PipelineBuilder<HttpResponseMessage> builder,
        Action<HttpStandardResilienceOptions, IServiceProvider>? configure,
        IServiceProvider services)
    {
        builder.TimeProvider = services.GetService<TimeProvider>() ?? TimeProvider.System;

        if (configure is null)
        {
            builder.AddStandardResilienceStrategies();
        }
        else
        {
            builder.AddStandardResilienceStrategies(options => configure(options, services));
        }

        // Do not touch builder.Name — the registry already set it to the pipeline key, which is
        // what makes the pipeline.name telemetry tag read "<client>/standard".
    }

    /// <summary>
    /// Configures the standard hedging pipeline: RateLimiter → TotalRequestTimeout → Hedging →
    /// CircuitBreaker → AttemptTimeout.
    /// </summary>
    /// <remarks>
    /// Shares its implementation with the public <c>AddStandardHedgingStrategies</c>, as
    /// <see cref="ConfigureStandard"/> does.
    /// </remarks>
    internal static void ConfigureHedging(
        PipelineBuilder<HttpResponseMessage> builder,
        Action<HttpStandardHedgingOptions, IServiceProvider>? configure,
        IServiceProvider services)
    {
        builder.TimeProvider = services.GetService<TimeProvider>() ?? TimeProvider.System;

        if (configure is null)
        {
            builder.AddStandardHedgingStrategies();
        }
        else
        {
            builder.AddStandardHedgingStrategies(options => configure(options, services));
        }
    }

    /// <summary>
    /// Configures a caller-defined pipeline, pre-seeding the time provider from the container so
    /// a registered <c>TimeProvider</c> works here too, and recording the handler's
    /// <paramref name="requestReplay"/> mode for the standard building blocks to check against.
    /// </summary>
    internal static void ConfigureCustom(
        PipelineBuilder<HttpResponseMessage> builder,
        Action<PipelineBuilder<HttpResponseMessage>, IServiceProvider> configure,
        IServiceProvider services,
        HttpRequestReplay requestReplay)
    {
        builder.TimeProvider = services.GetService<TimeProvider>() ?? TimeProvider.System;

        HandlerReplay.AddOrUpdate(builder, new StrongBox<HttpRequestReplay>(requestReplay));
        try
        {
            configure(builder, services);
        }
        finally
        {
            HandlerReplay.Remove(builder);
        }
    }

    /// <summary>
    /// Adds the standard strategies — the single implementation behind both
    /// <c>AddStandardResilienceHandler</c> and <c>AddStandardResilienceStrategies</c>.
    /// </summary>
    /// <remarks>
    /// This order passes Resilion's ordering validation with no errors and no warnings, so
    /// <c>ThrowOnOrderingErrors</c> is left at its default and warnings are not suppressed — if a
    /// future change makes the shape questionable, the build should say so.
    /// </remarks>
    internal static PipelineBuilder<HttpResponseMessage> AddStandard(
        PipelineBuilder<HttpResponseMessage> builder,
        Action<HttpStandardResilienceOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);

        HttpRequestReplay? handlerReplay = HandlerReplay.TryGetValue(builder, out var box) ? box.Value : null;

        var options = new HttpStandardResilienceOptions { TimeProvider = builder.TimeProvider };
        if (handlerReplay is { } seed)
        {
            options.RequestReplay = seed;
        }

        configure?.Invoke(options);
        options.Validate();

        if (handlerReplay is { } mode && options.RequestReplay != mode)
        {
            throw new InvalidOperationException(
                $"RequestReplay was set to {options.RequestReplay}, but this pipeline runs in a " +
                $"handler added by AddResilienceHandler with request replay {mode}. That handler " +
                "decides how each attempt obtains its request, so the option would be silently " +
                $"ignored. Pass HttpRequestReplay.{options.RequestReplay} as AddResilienceHandler's " +
                "requestReplay argument instead, and leave RequestReplay unset.");
        }

        return WithTimeProvider(builder, options.TimeProvider, options, static (b, o) =>
        {
            if (o.RateLimiter is not null)
            {
                b.AddRateLimiter(o.RateLimiter);
            }

            b.AddTimeout(o.TotalRequestTimeout);
            b.AddRetry(WithHttpDefaults(o.Retry));
            b.AddCircuitBreaker(WithHttpDefaults(o.CircuitBreaker));
            b.AddTimeout(o.AttemptTimeout);
        });
    }

    /// <summary>
    /// Adds the standard hedging strategies — the single implementation behind both
    /// <c>AddStandardHedgingHandler</c> and <c>AddStandardHedgingStrategies</c>.
    /// </summary>
    internal static PipelineBuilder<HttpResponseMessage> AddHedging(
        PipelineBuilder<HttpResponseMessage> builder,
        Action<HttpStandardHedgingOptions>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new HttpStandardHedgingOptions { TimeProvider = builder.TimeProvider };

        configure?.Invoke(options);
        options.Validate();

        // Hedged attempts overlap, and overlapping attempts cannot share one HttpRequestMessage.
        // AddStandardHedgingHandler forces CloneRequest for exactly this reason; on the composable
        // path the caller chooses the handler's mode, so check it rather than build a pipeline
        // that fails — or worse, half-works — under load.
        if (HandlerReplay.TryGetValue(builder, out var box) && box.Value != HttpRequestReplay.CloneRequest)
        {
            throw new InvalidOperationException(
                "The standard hedging strategies need HttpRequestReplay.CloneRequest, but this " +
                $"pipeline runs in a handler added by AddResilienceHandler with request replay " +
                $"{box.Value}. Hedged attempts run concurrently and cannot share one " +
                "HttpRequestMessage. Pass HttpRequestReplay.CloneRequest as AddResilienceHandler's " +
                "requestReplay argument.");
        }

        return WithTimeProvider(builder, options.TimeProvider, options, static (b, o) =>
        {
            if (o.RouteAttempt is not null)
            {
                b.AddStrategy(new HttpAttemptRoutingStrategy(o.RouteAttempt));
            }

            if (o.RateLimiter is not null)
            {
                b.AddRateLimiter(o.RateLimiter);
            }

            b.AddTimeout(o.TotalRequestTimeout);
            b.AddHedging(WithHttpDefaults(o.Hedging));
            b.AddCircuitBreaker(WithHttpDefaults(o.CircuitBreaker));
            b.AddTimeout(o.AttemptTimeout);
        });
    }

    /// <summary>
    /// Explains why the standard hedging pipeline built from <paramref name="options"/> cannot
    /// serve a synchronous <c>HttpClient.Send</c>, or returns <see langword="null"/> when it can.
    /// </summary>
    /// <remarks>
    /// Synchronous hedging is sequential-only: the core strategy runs one attempt after another
    /// and refuses parallel and latency modes, and any <c>HedgingDelayGenerator</c>, with an
    /// <see cref="InvalidOperationException"/>. This mirrors that exact condition so the handler
    /// can refuse first, with an HTTP-specific <see cref="NotSupportedException"/>, before the
    /// rate limiter takes a permit or the body is buffered. Degrading to sequential instead was
    /// rejected: a hedge that waits for the first attempt to finish is not a hedge, and the
    /// caller would have no sign their latency protection had gone. Sequential mode itself is the
    /// same on both paths, so it is allowed.
    /// <para>
    /// The core guard stays as the backstop should this check and the built pipeline ever
    /// disagree — for instance a <c>configure</c> delegate that is not deterministic.
    /// </para>
    /// </remarks>
    internal static string? SyncSendRefusal(HttpStandardHedgingOptions options)
    {
        var hedging = options.Hedging;
        if (hedging is null
            || (hedging.HedgingDelayGenerator is null
                && hedging.HedgingDelay == System.Threading.Timeout.InfiniteTimeSpan))
        {
            // Null Hedging fails options validation when the pipeline is built; not this
            // method's error to report.
            return null;
        }

        var mode = hedging.HedgingDelayGenerator is not null
            ? "a HedgingDelayGenerator is set"
            : hedging.HedgingDelay == TimeSpan.Zero
                ? "it is in parallel mode (Hedging.HedgingDelay = TimeSpan.Zero)"
                : $"it is in latency mode (Hedging.HedgingDelay = {hedging.HedgingDelay})";

        return "Synchronous HttpClient.Send is not supported by AddStandardHedgingHandler when " +
            mode + ". Synchronous hedging can only run attempts one after another, which would " +
            "silently remove the hedge. Use SendAsync / the async HttpClient methods, or set " +
            "Hedging.HedgingDelay to Timeout.InfiniteTimeSpan with no HedgingDelayGenerator for " +
            "sequential hedging, which Send supports.";
    }

    /// <summary>
    /// Runs <paramref name="add"/> with the builder's time provider temporarily set to
    /// <paramref name="timeProvider"/>.
    /// </summary>
    /// <remarks>
    /// Every <c>Add*</c> captures <c>builder.TimeProvider</c> at add time into the strategy it
    /// creates, so the options' clock must be on the builder while the standard strategies are
    /// added. It is restored afterwards so that strategies the caller composes after the standard
    /// ones keep the builder's clock: an options property should not reconfigure the builder.
    /// </remarks>
    private static PipelineBuilder<HttpResponseMessage> WithTimeProvider<TOptions>(
        PipelineBuilder<HttpResponseMessage> builder,
        TimeProvider timeProvider,
        TOptions options,
        Action<PipelineBuilder<HttpResponseMessage>, TOptions> add)
    {
        var previous = builder.TimeProvider;
        builder.TimeProvider = timeProvider;
        try
        {
            add(builder, options);
        }
        finally
        {
            builder.TimeProvider = previous;
        }

        return builder;
    }

    /// <summary>
    /// Substitutes the HTTP transient predicate when the caller left <c>ShouldHandle</c> null,
    /// and — for retry — the <c>Retry-After</c> reader when they left <c>DelayGenerator</c> null.
    /// </summary>
    /// <remarks>
    /// This is the single place the HTTP defaults are applied. Without it, replacing an options
    /// record wholesale — <c>o.Retry = new() { MaxRetryAttempts = 5 }</c> — would silently drop
    /// 5xx/408/429 handling and leave a retry that only fires on exceptions, and would stop
    /// honouring <c>Retry-After</c>. To opt out of the latter, set
    /// <c>DelayGenerator = _ =&gt; null</c>.
    /// </remarks>
    private static RetryStrategyOptions<HttpResponseMessage> WithHttpDefaults(
        RetryStrategyOptions<HttpResponseMessage> options)
        => options.ShouldHandle is not null && options.DelayGenerator is not null
            ? options
            : options with
            {
                ShouldHandle = options.ShouldHandle ?? HttpResiliencePredicates.IsTransient,
                DelayGenerator = options.DelayGenerator ?? HttpRetryAfter.GetDelay,
            };

    /// <inheritdoc cref="WithHttpDefaults(RetryStrategyOptions{HttpResponseMessage})"/>
    private static CircuitBreakerStrategyOptions<HttpResponseMessage> WithHttpDefaults(
        CircuitBreakerStrategyOptions<HttpResponseMessage> options)
        => options.ShouldHandle is null
            ? options with { ShouldHandle = HttpResiliencePredicates.IsTransient }
            : options;

    /// <inheritdoc cref="WithHttpDefaults(RetryStrategyOptions{HttpResponseMessage})"/>
    private static HedgingStrategyOptions<HttpResponseMessage> WithHttpDefaults(
        HedgingStrategyOptions<HttpResponseMessage> options)
        => options.ShouldHandle is null
            ? options with { ShouldHandle = HttpResiliencePredicates.IsTransient }
            : options;
}
