using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Resilion;
using Resilion.Extensions;
using Resilion.Http;
using Resilion.Http.Configuration;
using Resilion.Http.Internal;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Adds Resilion resilience pipelines to an <see cref="IHttpClientBuilder"/>.
/// </summary>
/// <remarks>
/// No method here takes an optional parameter, and that is deliberate: adding a parameter to a
/// method that already has one is source-compatible but <em>binary</em>-breaking, so a shared
/// internal package that wraps these and ships as a binary would need recompiling. Distinct
/// overloads cost nothing at the call site — <c>AddStandardResilienceHandler()</c> still compiles —
/// and keep RS0026/RS0027 clean on a surface that is about to be frozen.
/// <para>
/// Deliberately in the <c>Microsoft.Extensions.DependencyInjection</c> namespace, which is in
/// ASP.NET Core's implicit usings, so these methods are discoverable with no extra <c>using</c> —
/// the convention for <see cref="IHttpClientBuilder"/> extensions. This differs from
/// <c>Resilion.RateLimiting</c>, which keeps its extensions in its own namespace.
/// </para>
/// </remarks>
public static class ResilionHttpClientBuilderExtensions
{
    /// <summary>
    /// Adds the standard resilience pipeline to the client: rate limiter (off by default), total
    /// timeout, retry, circuit breaker, and per-attempt timeout.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <returns>The builder for chaining.</returns>
    /// <remarks>
    /// The pipeline is built by
    /// <see cref="HttpPipelineBuilderExtensions.AddStandardResilienceStrategies(PipelineBuilder{HttpResponseMessage})"/>.
    /// To extend it — for example with chaos — call that inside <c>AddResilienceHandler</c>
    /// instead of copying the defaults.
    /// </remarks>
    public static IHttpClientBuilder AddStandardResilienceHandler(this IHttpClientBuilder builder)
        => AddStandardResilienceHandlerCore(builder, configure: null);

    /// <summary>
    /// Adds the standard resilience pipeline to the client, adjusting the defaults.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="configure">Adjusts the defaults.</param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddStandardResilienceHandler(
        this IHttpClientBuilder builder,
        Action<HttpStandardResilienceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return AddStandardResilienceHandlerCore(builder, (options, _) => configure(options));
    }

    /// <summary>
    /// Adds the standard resilience pipeline to the client, with access to the service provider
    /// when configuring it.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="configure">
    /// Adjusts the defaults. The <see cref="IServiceProvider"/> is the <strong>root</strong>
    /// provider, so resolving a scoped service from it is a captive dependency — resolve
    /// singletons only.
    /// </param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddStandardResilienceHandler(
        this IHttpClientBuilder builder,
        Action<HttpStandardResilienceOptions, IServiceProvider> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return AddStandardResilienceHandlerCore(builder, configure);
    }

    /// <summary>
    /// Adds the standard resilience pipeline to the client, reading its settings from
    /// configuration.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="section">
    /// A section in the shape of <see cref="HttpStandardResilienceConfiguration"/>. Missing keys
    /// keep the HTTP defaults, and so does a missing section.
    /// </param>
    /// <returns>The builder for chaining.</returns>
    /// <remarks>
    /// The section is read whenever the pipeline is built, not when this is called. A changed
    /// value takes effect for a client only after its pipeline is rebuilt; there is no reload.
    /// </remarks>
    public static IHttpClientBuilder AddStandardResilienceHandler(
        this IHttpClientBuilder builder,
        IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return AddStandardResilienceHandlerCore(builder, (options, _) =>
            HttpConfigurationMapping.Bind<HttpStandardResilienceConfiguration>(section).ApplyTo(options));
    }

    /// <summary>
    /// Adds the standard resilience pipeline to the client, reading its settings from
    /// configuration and then adjusting them in code.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="section">
    /// A section in the shape of <see cref="HttpStandardResilienceConfiguration"/>.
    /// </param>
    /// <param name="configure">
    /// Runs after the section is applied, so it sees the configured values and can add what
    /// configuration cannot hold: predicates, event handlers, a rate limiter.
    /// </param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddStandardResilienceHandler(
        this IHttpClientBuilder builder,
        IConfigurationSection section,
        Action<HttpStandardResilienceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(configure);
        return AddStandardResilienceHandlerCore(builder, (options, _) =>
        {
            HttpConfigurationMapping.Bind<HttpStandardResilienceConfiguration>(section).ApplyTo(options);
            configure(options);
        });
    }

    private static IHttpClientBuilder AddStandardResilienceHandlerCore(
        IHttpClientBuilder builder,
        Action<HttpStandardResilienceOptions, IServiceProvider>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var pipelineKey = PipelineKey(builder, "standard");
        Register(builder, pipelineKey, (b, sp) => HttpPipelineFactory.ConfigureStandard(b, configure, sp));

        // RequestReplay lives on the options, which are only materialised while the pipeline is
        // built. ConfigureStandard records it on that pipeline, so read it back from the pipeline
        // the handler runs rather than running the caller's configure delegate a second time.
        return AddHandler(builder, pipelineKey, static pipeline =>
            pipeline.ExtensionState is HttpRequestReplay replay ? replay : HttpRequestReplay.ReuseRequest);
    }

    /// <summary>
    /// Adds the standard hedging pipeline to the client: rate limiter (off by default), total
    /// timeout, hedging, circuit breaker, and per-attempt timeout.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <returns>The builder for chaining.</returns>
    /// <remarks>
    /// Always clones the request per attempt, and therefore always buffers the request body.
    /// <para>
    /// The pipeline is built by
    /// <see cref="HttpPipelineBuilderExtensions.AddStandardHedgingStrategies(PipelineBuilder{HttpResponseMessage})"/>,
    /// which you can compose into <c>AddResilienceHandler</c> with
    /// <see cref="HttpRequestReplay.CloneRequest"/> to extend it.
    /// </para>
    /// </remarks>
    public static IHttpClientBuilder AddStandardHedgingHandler(this IHttpClientBuilder builder)
        => AddStandardHedgingHandlerCore(builder, configure: null);

    /// <summary>
    /// Adds the standard hedging pipeline to the client, adjusting the defaults.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="configure">Adjusts the defaults.</param>
    /// <returns>The builder for chaining.</returns>
    /// <remarks>
    /// Always clones the request per attempt, and therefore always buffers the request body.
    /// </remarks>
    public static IHttpClientBuilder AddStandardHedgingHandler(
        this IHttpClientBuilder builder,
        Action<HttpStandardHedgingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return AddStandardHedgingHandlerCore(builder, (options, _) => configure(options));
    }

    /// <summary>
    /// Adds the standard hedging pipeline to the client, with access to the service provider when
    /// configuring it.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="configure">
    /// Adjusts the defaults. The <see cref="IServiceProvider"/> is the <strong>root</strong>
    /// provider.
    /// </param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddStandardHedgingHandler(
        this IHttpClientBuilder builder,
        Action<HttpStandardHedgingOptions, IServiceProvider> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return AddStandardHedgingHandlerCore(builder, configure);
    }

    /// <summary>
    /// Adds the standard hedging pipeline to the client, reading its settings from configuration.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="section">
    /// A section in the shape of <see cref="HttpStandardHedgingConfiguration"/>. Missing keys keep
    /// the HTTP defaults, and so does a missing section.
    /// </param>
    /// <returns>The builder for chaining.</returns>
    /// <remarks>
    /// Always clones the request per attempt. The section is read whenever the pipeline is built;
    /// there is no reload.
    /// </remarks>
    public static IHttpClientBuilder AddStandardHedgingHandler(
        this IHttpClientBuilder builder,
        IConfigurationSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        return AddStandardHedgingHandlerCore(builder, (options, _) =>
            HttpConfigurationMapping.Bind<HttpStandardHedgingConfiguration>(section).ApplyTo(options));
    }

    /// <summary>
    /// Adds the standard hedging pipeline to the client, reading its settings from configuration
    /// and then adjusting them in code.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="section">
    /// A section in the shape of <see cref="HttpStandardHedgingConfiguration"/>.
    /// </param>
    /// <param name="configure">Runs after the section is applied.</param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddStandardHedgingHandler(
        this IHttpClientBuilder builder,
        IConfigurationSection section,
        Action<HttpStandardHedgingOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(section);
        ArgumentNullException.ThrowIfNull(configure);
        return AddStandardHedgingHandlerCore(builder, (options, _) =>
        {
            HttpConfigurationMapping.Bind<HttpStandardHedgingConfiguration>(section).ApplyTo(options);
            configure(options);
        });
    }

    private static IHttpClientBuilder AddStandardHedgingHandlerCore(
        IHttpClientBuilder builder,
        Action<HttpStandardHedgingOptions, IServiceProvider>? configure)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var pipelineKey = PipelineKey(builder, "hedging");
        Register(builder, pipelineKey, (b, sp) => HttpPipelineFactory.ConfigureHedging(b, configure, sp));

        // Hedged attempts can overlap, so cloning is mandatory. Eager disposal is decided by the
        // built pipeline: only sequential hedging gets it. So is whether HttpClient.Send is
        // honoured: asked of the pipeline the handler runs, rather than of options built a second
        // time, which a configuration section could have changed in between.
        return AddHandler(
            builder, pipelineKey,
            static _ => HttpRequestReplay.CloneRequest,
            refuseUnsupportedSyncSend: true);
    }

    /// <summary>
    /// Adds a custom resilience pipeline to the client under the given key.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="key">A name for this pipeline, unique within the client.</param>
    /// <param name="configure">Builds the pipeline.</param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddResilienceHandler(
        this IHttpClientBuilder builder,
        string key,
        Action<PipelineBuilder<HttpResponseMessage>> configure)
        => builder.AddResilienceHandler(key, configure, HttpRequestReplay.ReuseRequest);

    /// <summary>
    /// Adds a custom resilience pipeline to the client under the given key, choosing how each
    /// attempt obtains its request.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="key">A name for this pipeline, unique within the client.</param>
    /// <param name="configure">Builds the pipeline.</param>
    /// <param name="requestReplay">Whether each attempt sends the original request or a clone.</param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddResilienceHandler(
        this IHttpClientBuilder builder,
        string key,
        Action<PipelineBuilder<HttpResponseMessage>> configure,
        HttpRequestReplay requestReplay)
    {
        ArgumentNullException.ThrowIfNull(configure);
        return builder.AddResilienceHandler(key, (b, _) => configure(b), requestReplay);
    }

    /// <summary>
    /// Adds a custom resilience pipeline to the client under the given key, with access to the
    /// service provider when building it.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="key">A name for this pipeline, unique within the client.</param>
    /// <param name="configure">
    /// Builds the pipeline. The <see cref="IServiceProvider"/> is the <strong>root</strong>
    /// provider.
    /// </param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddResilienceHandler(
        this IHttpClientBuilder builder,
        string key,
        Action<PipelineBuilder<HttpResponseMessage>, IServiceProvider> configure)
        => builder.AddResilienceHandler(key, configure, HttpRequestReplay.ReuseRequest);

    /// <summary>
    /// Adds a custom resilience pipeline to the client under the given key, with access to the
    /// service provider and an explicit request-replay mode.
    /// </summary>
    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="key">A name for this pipeline, unique within the client.</param>
    /// <param name="configure">
    /// Builds the pipeline. The <see cref="IServiceProvider"/> is the <strong>root</strong>
    /// provider.
    /// </param>
    /// <param name="requestReplay">Whether each attempt sends the original request or a clone.</param>
    /// <returns>The builder for chaining.</returns>
    public static IHttpClientBuilder AddResilienceHandler(
        this IHttpClientBuilder builder,
        string key,
        Action<PipelineBuilder<HttpResponseMessage>, IServiceProvider> configure,
        HttpRequestReplay requestReplay)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(configure);

        var pipelineKey = PipelineKey(builder, key);
        Register(builder, pipelineKey, (b, sp) => HttpPipelineFactory.ConfigureCustom(b, configure, sp, requestReplay));

        // A caller-built pipeline may contain hedging, so attempts cannot be assumed sequential.
        return AddHandler(builder, pipelineKey, _ => requestReplay);
    }

    /// <summary>
    /// Keys the pipeline by client name and kind, e.g. <c>"api/standard"</c>.
    /// </summary>
    /// <remarks>
    /// The slash cannot appear in a C# identifier-shaped client name, so this is unlikely to
    /// collide with a hand-registered pipeline key. Typed pipelines are additionally keyed by
    /// result type in the registry, so even an identical key registered for a different
    /// <c>TResult</c> is a separate entry.
    /// </remarks>
    private static string PipelineKey(IHttpClientBuilder builder, string kind)
        => $"{builder.Name}/{kind}";

    /// <summary>
    /// Registers the pipeline with the shared registry, configured from the root provider.
    /// </summary>
    /// <remarks>
    /// Uses the registry's <see cref="IServiceProvider"/>-taking factory, which receives the
    /// provider the registry singleton was resolved from — the <strong>root</strong> provider, never
    /// the ~2-minute scope <see cref="IHttpClientFactory"/> builds handler chains in. That is the
    /// same provider the previous mutable accessor carried, but bound when the registry is
    /// constructed rather than written by the handler factory just before resolving, so it is also
    /// right when the pipeline is resolved without a handler (straight from the registry, or as a
    /// keyed service), and when two containers are built from one <see cref="IServiceCollection"/>.
    /// <para>
    /// Registered through <c>ConfigureResiliencePipelineRegistry</c>, because
    /// <c>AddResiliencePipeline</c> has no provider-taking overload. That phase runs before the
    /// <c>AddResiliencePipeline</c> registrations, which changes nothing observable: registering
    /// does not build, and no pipeline can be built until the registry has been constructed.
    /// </para>
    /// </remarks>
    private static void Register(
        IHttpClientBuilder builder,
        string pipelineKey,
        Action<PipelineBuilder<HttpResponseMessage>, IServiceProvider> configure)
    {
        ThrowIfKeyAlreadyRegistered(builder, pipelineKey);

        builder.Services.AddSingleton(new ResilionHttpPipelineMarker(pipelineKey));
        builder.Services.ConfigureResiliencePipelineRegistry(registry =>
            registry.RegisterPipeline(pipelineKey, configure));

        // AddResiliencePipeline also registers every pipeline as a keyed singleton; keep that, so
        // switching registration routes does not silently drop [FromKeyedServices] resolution.
        builder.Services.TryAddKeyedSingleton<Pipeline<HttpResponseMessage>>(pipelineKey, static (sp, key) =>
            sp.GetRequiredService<ResiliencePipelineRegistry<string>>()
                .GetPipeline<HttpResponseMessage>((string)key!));
    }

    /// <param name="builder">The HTTP client builder.</param>
    /// <param name="pipelineKey">The registry key of the handler's pipeline.</param>
    /// <param name="resolveReplay">Works out the request-replay mode from the built pipeline.</param>
    /// <param name="refuseUnsupportedSyncSend">
    /// Refuse <c>HttpClient.Send</c>, before anything is buffered or sent, when a strategy in the
    /// built pipeline refuses its synchronous path. In the standard hedging pipeline only hedging
    /// can, and only when it is not sequential — whatever its attempt count.
    /// </param>
    private static IHttpClientBuilder AddHandler(
        IHttpClientBuilder builder,
        string pipelineKey,
        Func<Pipeline<HttpResponseMessage>, HttpRequestReplay> resolveReplay,
        bool refuseUnsupportedSyncSend = false)
    {
        builder.AddHttpMessageHandler(sp =>
        {
            var pipeline = sp.GetRequiredService<IPipelineProvider<string>>()
                .GetPipeline<HttpResponseMessage>(pipelineKey);

            // Asked of the built pipeline rather than assumed per handler kind, so a pipeline from
            // AddResilienceHandler, or a sequential hedging pipeline, disposes a discarded response
            // as soon as the next attempt starts whenever its attempts provably cannot overlap.
            // The replay mode and the sync-send refusal come from the same instance, so neither
            // reruns the caller's configuration, and a rebuilt pipeline brings its own.
            var syncSendRefusal = refuseUnsupportedSyncSend && pipeline.RequiresAsyncExecution
                ? HttpPipelineFactory.ConcurrentHedgingSyncSendRefusal
                : null;

            return new ResilienceHandler(
                pipeline, resolveReplay(pipeline), sequentialAttempts: !pipeline.MayRunAttemptsConcurrently, syncSendRefusal);
        });

        return builder;
    }

    /// <summary>
    /// Fails at registration time on a duplicate key, rather than letting the registry throw on
    /// first resolve where the error is far from its cause.
    /// </summary>
    private static void ThrowIfKeyAlreadyRegistered(IHttpClientBuilder builder, string pipelineKey)
    {
        foreach (var descriptor in builder.Services)
        {
            if (descriptor.ServiceType == typeof(ResilionHttpPipelineMarker)
                && descriptor.ImplementationInstance is ResilionHttpPipelineMarker marker
                && marker.PipelineKey == pipelineKey)
            {
                throw new InvalidOperationException(
                    $"A Resilion resilience handler is already registered for HTTP client " +
                    $"'{builder.Name}' under the key '{pipelineKey}'. Use AddResilienceHandler " +
                    "with a distinct key to add a second pipeline to the same client.");
            }
        }
    }
}
