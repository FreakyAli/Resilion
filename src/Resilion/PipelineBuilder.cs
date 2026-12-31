using Resilion.Internal;

namespace Resilion;

/// <summary>
/// Shared state and behavior for <see cref="PipelineBuilder"/> and <see cref="PipelineBuilder{TResult}"/>:
/// the pipeline name, <see cref="System.TimeProvider"/>, and ordering-warning configuration.
/// </summary>
/// <remarks>
/// Builders are not thread-safe and should not be shared. Build once, then cache and reuse
/// the resulting pipeline.
/// </remarks>
public abstract class PipelineBuilderBase
{
    /// <summary>
    /// Gets or sets an optional name for the pipeline, used in telemetry and diagnostics.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the <see cref="System.TimeProvider"/> used by time-dependent strategies.
    /// Defaults to <see cref="System.TimeProvider.System"/>.
    /// </summary>
    public TimeProvider TimeProvider { get; set; } = TimeProvider.System;

    /// <summary>
    /// When <c>true</c>, suppresses ordering validation entirely (both errors and warnings) at
    /// build time. Defaults to <c>false</c>.
    /// </summary>
    public bool SuppressOrderingWarnings { get; set; }

    /// <summary>
    /// When <c>true</c>, dangerous strategy misorderings (CircuitBreaker outside Retry, Fallback
    /// not outermost) throw <see cref="InvalidOperationException"/> at build time
    /// instead of only warning. Defaults to <c>true</c> — these misorderings are essentially
    /// always a bug. Situational misorderings (3+ Timeouts, Hedging + Retry together) always
    /// remain advisory regardless of this setting. Has no effect when
    /// <see cref="SuppressOrderingWarnings"/> is <c>true</c>.
    /// </summary>
    public bool ThrowOnOrderingErrors { get; set; } = true;

    /// <summary>
    /// Optional callback that receives ordering validation warnings at build time (both the
    /// advisory warnings, and the dangerous-misordering errors when <see cref="ThrowOnOrderingErrors"/>
    /// is <c>false</c>). When null, warnings are written to <see cref="System.Diagnostics.Debug.WriteLine(string)"/>.
    /// </summary>
    public Action<string>? OnValidationWarning { get; set; }

    /// <summary>
    /// Gets or sets per-pipeline telemetry options: metric enrichers, event listeners and severity
    /// overrides. Snapshotted at <c>Build()</c>. When <see langword="null"/> (the default), the
    /// pipeline emits only the standard tags, at no extra cost.
    /// </summary>
    public ResilionTelemetryOptions? TelemetryOptions { get; set; }

    private protected bool Built { get; set; }

    private protected void ThrowIfBuilt()
    {
        if (Built)
        {
            throw new InvalidOperationException(
                "This builder has already been built. Create a new builder for a new pipeline.");
        }
    }

    /// <summary>
    /// Applies ordering validation: throws for errors when configured to, otherwise emits both
    /// errors and warnings through the advisory path.
    /// </summary>
    private protected void ApplyOrderingValidation(OrderingValidationResult result)
    {
        if (ThrowOnOrderingErrors && result.Errors.Count > 0)
        {
            throw new InvalidOperationException(
                "Pipeline has dangerous strategy ordering: " + string.Join(" ", result.Errors) +
                " Fix the ordering, or set ThrowOnOrderingErrors = false to only warn.");
        }

        EmitWarnings(result.Errors);
        EmitWarnings(result.Warnings);
    }

    private void EmitWarnings(List<string> warnings)
    {
        foreach (var warning in warnings)
        {
            if (OnValidationWarning is not null)
            {
                OnValidationWarning(warning);
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"[Resilion] Ordering warning: {warning}");
            }
        }
    }
}

/// <summary>
/// Builds a <see cref="Pipeline"/> by composing resilience strategies. Strategies execute
/// outermost to innermost — the first strategy added is the first to see each call.
/// </summary>
/// <remarks>
/// The canonical strategy order is: RateLimiter → TotalTimeout → Retry → CircuitBreaker → AttemptTimeout.
/// </remarks>
public sealed class PipelineBuilder : PipelineBuilderBase
{
    private readonly List<Func<PipelineComponent, PipelineComponent>> _componentFactories = [];
    private readonly List<StrategyType> _strategyTypes = [];

    /// <summary>
    /// Adds a non-generic strategy to the pipeline.
    /// </summary>
    /// <param name="strategy">The strategy to add.</param>
    /// <returns>This builder for chaining.</returns>
    public PipelineBuilder AddStrategy(Strategy strategy)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(strategy);
        _componentFactories.Add(next => new StrategyComponent(strategy, next));
        _strategyTypes.Add(StrategyType.Unknown);
        return this;
    }

    internal PipelineBuilder AddStrategy(Strategy strategy, StrategyType type)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(strategy);
        _componentFactories.Add(next => new StrategyComponent(strategy, next));
        _strategyTypes.Add(type);
        return this;
    }

    /// <summary>
    /// Flattens another pipeline's strategies into this builder, enabling composition of pre-built pipelines.
    /// </summary>
    /// <param name="pipeline">The pipeline whose strategies will be added.</param>
    /// <returns>This builder for chaining.</returns>
    public PipelineBuilder AddPipeline(Pipeline pipeline)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(pipeline);
        var outerComponent = pipeline.Component;
        var telemetry = pipeline.Telemetry;
        _componentFactories.Add(next => new DelegatingComponent(outerComponent, next, telemetry));
        _strategyTypes.Add(StrategyType.Custom);
        return this;
    }

    /// <summary>
    /// Builds the pipeline. The builder should not be used after calling this method —
    /// doing so throws <see cref="InvalidOperationException"/>.
    /// </summary>
    /// <returns>An immutable, thread-safe <see cref="Pipeline"/>.</returns>
    public Pipeline Build()
    {
        ThrowIfBuilt();
        Built = true;

        if (_componentFactories.Count == 0)
        {
            var emptyTelemetry = PipelineTelemetry.Create(TelemetryOptions);
            return Name is not null || emptyTelemetry is not null
                ? new Pipeline(PipelineComponent.Empty, name: Name, telemetry: emptyTelemetry)
                : Pipeline.Empty;
        }

        // Validate ordering unless suppressed.
        if (!SuppressOrderingWarnings && _strategyTypes.Count >= 2)
        {
            ApplyOrderingValidation(OrderingValidator.Validate(_strategyTypes));
        }

        var component = PipelineComponent.Empty;
        for (var i = _componentFactories.Count - 1; i >= 0; i--)
        {
            component = _componentFactories[i](component);
        }

        return new Pipeline(component, name: Name, telemetry: PipelineTelemetry.Create(TelemetryOptions));
    }
}

/// <summary>
/// Builds a <see cref="Pipeline{TResult}"/> by composing resilience strategies. Supports both
/// non-generic strategies (Timeout, RateLimiter) and typed strategies (Fallback, Hedging).
/// </summary>
/// <typeparam name="TResult">The result type for the pipeline.</typeparam>
public sealed class PipelineBuilder<TResult> : PipelineBuilderBase
{
    private readonly List<Func<PipelineComponent, PipelineComponent>> _componentFactories = [];
    private readonly List<StrategyType> _strategyTypes = [];

    /// <summary>
    /// State an extension package records while configuring, carried onto the built pipeline as
    /// <see cref="Pipeline{TResult}.ExtensionState"/>, so it stays tied to that pipeline instance
    /// across rebuilds instead of being worked out again from options that may have changed.
    /// </summary>
    internal object? ExtensionState { get; set; }

    /// <summary>
    /// Adds a non-generic strategy (e.g., Timeout, RateLimiter) to the typed pipeline.
    /// </summary>
    public PipelineBuilder<TResult> AddStrategy(Strategy strategy)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(strategy);
        _componentFactories.Add(next => new StrategyComponent(strategy, next));
        _strategyTypes.Add(StrategyType.Unknown);
        return this;
    }

    internal PipelineBuilder<TResult> AddStrategy(Strategy strategy, StrategyType type)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(strategy);
        _componentFactories.Add(next => new StrategyComponent(strategy, next));
        _strategyTypes.Add(type);
        return this;
    }

    /// <summary>
    /// Adds a typed strategy (e.g., Fallback, result-based Retry) to the pipeline.
    /// </summary>
    public PipelineBuilder<TResult> AddStrategy(Strategy<TResult> strategy)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(strategy);
        _componentFactories.Add(next => new TypedStrategyComponent<TResult>(strategy, next));
        _strategyTypes.Add(StrategyType.Unknown);
        return this;
    }

    internal PipelineBuilder<TResult> AddStrategy(Strategy<TResult> strategy, StrategyType type)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(strategy);
        _componentFactories.Add(next => new TypedStrategyComponent<TResult>(strategy, next));
        _strategyTypes.Add(type);
        return this;
    }

    /// <summary>
    /// Adds a delegate-based strategy for quick inline resilience logic.
    /// </summary>
    public PipelineBuilder<TResult> AddStrategy(
        string name,
        Func<ResilienceContext, Func<ResilienceContext, ValueTask<Outcome<TResult>>>, ValueTask<Outcome<TResult>>> handler)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(handler);
        _componentFactories.Add(next =>
            new TypedStrategyComponent<TResult>(new DelegateStrategy<TResult>(name, handler), next));
        _strategyTypes.Add(StrategyType.Custom);
        return this;
    }

    /// <summary>
    /// Flattens another typed pipeline's strategies into this builder.
    /// </summary>
    public PipelineBuilder<TResult> AddPipeline(Pipeline<TResult> pipeline)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(pipeline);
        var outerComponent = pipeline.Component;
        var telemetry = pipeline.Telemetry;
        _componentFactories.Add(next => new DelegatingComponent(outerComponent, next, telemetry));
        _strategyTypes.Add(StrategyType.Custom);
        return this;
    }

    /// <summary>
    /// Flattens a non-generic pipeline's strategies into this typed builder.
    /// </summary>
    public PipelineBuilder<TResult> AddPipeline(Pipeline pipeline)
    {
        ThrowIfBuilt();
        ArgumentNullException.ThrowIfNull(pipeline);
        var outerComponent = pipeline.Component;
        var telemetry = pipeline.Telemetry;
        _componentFactories.Add(next => new DelegatingComponent(outerComponent, next, telemetry));
        _strategyTypes.Add(StrategyType.Custom);
        return this;
    }

    /// <summary>
    /// Builds the pipeline. The builder should not be used after calling this method —
    /// doing so throws <see cref="InvalidOperationException"/>.
    /// </summary>
    public Pipeline<TResult> Build()
    {
        ThrowIfBuilt();
        Built = true;

        if (_componentFactories.Count == 0)
        {
            var emptyTelemetry = PipelineTelemetry.Create(TelemetryOptions);
            return Name is not null || emptyTelemetry is not null || ExtensionState is not null
                ? new Pipeline<TResult>(PipelineComponent.Empty, name: Name, telemetry: emptyTelemetry)
                {
                    ExtensionState = ExtensionState,
                }
                : Pipeline<TResult>.Empty;
        }

        if (!SuppressOrderingWarnings && _strategyTypes.Count >= 2)
        {
            ApplyOrderingValidation(OrderingValidator.Validate(_strategyTypes));
        }

        var component = PipelineComponent.Empty;
        for (var i = _componentFactories.Count - 1; i >= 0; i--)
        {
            component = _componentFactories[i](component);
        }

        return new Pipeline<TResult>(component, name: Name, telemetry: PipelineTelemetry.Create(TelemetryOptions))
        {
            ExtensionState = ExtensionState,
        };
    }
}

/// <summary>
/// Internal strategy wrapper for delegate-based strategies on typed pipelines.
/// </summary>
internal sealed class DelegateStrategy<TResult> : Strategy<TResult>
{
    private readonly string _name;
    private readonly Func<ResilienceContext, Func<ResilienceContext, ValueTask<Outcome<TResult>>>, ValueTask<Outcome<TResult>>> _handler;

    internal DelegateStrategy(
        string name,
        Func<ResilienceContext, Func<ResilienceContext, ValueTask<Outcome<TResult>>>, ValueTask<Outcome<TResult>>> handler)
    {
        _name = name;
        _handler = handler;
    }

    protected internal override ValueTask<Outcome<TResult>> ExecuteAsync(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
        => _handler(context, callback);

    public override string ToString() => $"DelegateStrategy<{typeof(TResult).Name}>({_name})";
}

/// <summary>
/// Internal component that delegates to an existing pipeline's component chain,
/// then continues to the next component in the current chain.
/// </summary>
internal sealed class DelegatingComponent : PipelineComponent
{
    private readonly PipelineComponent _inner;
    private readonly PipelineComponent _next;
    private readonly PipelineTelemetry? _innerTelemetry;

    /// <param name="inner">The composed pipeline's chain.</param>
    /// <param name="next">The rest of this pipeline's chain.</param>
    /// <param name="innerTelemetry">
    /// The composed pipeline's own telemetry options, or <see langword="null"/> if it was built
    /// without any, in which case its strategies report with this pipeline's.
    /// </param>
    internal DelegatingComponent(PipelineComponent inner, PipelineComponent next, PipelineTelemetry? innerTelemetry = null)
    {
        _inner = inner;
        _next = next;
        _innerTelemetry = innerTelemetry;
    }

    internal override bool MayRunAttemptsConcurrently
        => _inner.MayRunAttemptsConcurrently || _next.MayRunAttemptsConcurrently;

    internal override bool RequiresAsyncExecution
        => _inner.RequiresAsyncExecution || _next.RequiresAsyncExecution;

    // A composed pipeline's components are shared with that pipeline's own standalone use, so
    // they cannot assume the terminal in the slot is theirs. The nested segment, and everything
    // after it, runs the closure-based chain — exactly the pre-#4 behaviour for AddPipeline.
    internal override ValueTask<Outcome<TResult>> ExecuteChainAsync<TResult>(ResilienceContext context)
        => ExecuteAsync((Func<ResilienceContext, ValueTask<Outcome<TResult>>>)context.ChainTerminal!, context);

    internal override Outcome<TResult> ExecuteChain<TResult>(ResilienceContext context)
        => Execute((Func<ResilienceContext, Outcome<TResult>>)context.ChainTerminal!, context);

    internal override ValueTask<Outcome<TResult>> ExecuteAsync<TResult>(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        if (_innerTelemetry is null)
        {
            return _inner.ExecuteAsync(
                ctx => _next.ExecuteAsync(callback, ctx),
                context);
        }

        return ExecuteWithInnerTelemetryAsync(callback, context);
    }

    internal override Outcome<TResult> Execute<TResult>(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        if (_innerTelemetry is null)
        {
            return _inner.Execute(
                ctx => _next.Execute(callback, ctx),
                context);
        }

        var outer = context.Telemetry;
        context.Telemetry = _innerTelemetry;
        try
        {
            return _inner.Execute(
                ctx =>
                {
                    // The rest of this pipeline reports with its own options, and the composed
                    // pipeline's strategies resume with theirs once it returns.
                    var inner = ctx.Telemetry;
                    ctx.Telemetry = outer;
                    try
                    {
                        return _next.Execute(callback, ctx);
                    }
                    finally
                    {
                        ctx.Telemetry = inner;
                    }
                },
                context);
        }
        finally
        {
            context.Telemetry = outer;
        }
    }

    /// <summary>
    /// Runs the composed pipeline with its own telemetry options on the context, and the rest of
    /// this pipeline with this one's. Hedged attempts copy the context's telemetry when they
    /// launch, so they report with the composed pipeline's options as well.
    /// </summary>
    private async ValueTask<Outcome<TResult>> ExecuteWithInnerTelemetryAsync<TResult>(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context)
    {
        var outer = context.Telemetry;
        context.Telemetry = _innerTelemetry;
        try
        {
            return await _inner.ExecuteAsync(
                async ctx =>
                {
                    var inner = ctx.Telemetry;
                    ctx.Telemetry = outer;
                    try
                    {
                        return await _next.ExecuteAsync(callback, ctx).ConfigureAwait(ctx.ContinueOnCapturedContext);
                    }
                    finally
                    {
                        ctx.Telemetry = inner;
                    }
                },
                context).ConfigureAwait(context.ContinueOnCapturedContext);
        }
        finally
        {
            context.Telemetry = outer;
        }
    }

    public override void Dispose()
    {
        // Don't dispose inner — it may be shared via AddPipeline.
        // Dispose next — it's part of this pipeline's chain and must be cleaned up.
        _next.Dispose();
    }

    public override async ValueTask DisposeAsync()
    {
        // Don't dispose inner — it may be shared via AddPipeline.
        // Dispose next asynchronously — it's part of this pipeline's chain and must be cleaned up.
        await _next.DisposeAsync().ConfigureAwait(false);
    }
}
