using System.Runtime.ExceptionServices;
using Resilion.Internal;

namespace Resilion;

/// <summary>
/// Executes operations with resilience. Strategies in the pipeline can react to exceptions
/// but do not inspect result values. Use this when you don't need result-based predicates
/// (e.g., timeout, rate limiting, exception-only retry).
/// </summary>
/// <remarks>
/// <para>
/// Pipelines are thread-safe and immutable after construction. Build once, cache, and reuse.
/// </para>
/// <para>
/// For pipelines that need to inspect return values (e.g., retry on HTTP 500, fallback),
/// use <see cref="Pipeline{TResult}"/>.
/// </para>
/// </remarks>
public sealed class Pipeline : IDisposable, IAsyncDisposable
{
    private readonly PipelineComponent _component;
    private readonly ResilienceContextPool _pool;
    private readonly string? _name;
    private readonly PipelineTelemetry? _telemetry;

    /// <summary>
    /// Gets whether executing this pipeline may invoke your callback again while an earlier
    /// invocation is still running — overlapping attempts.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see langword="false"/> means every attempt finishes before the next begins, so an attempt's
    /// result can be cleaned up as soon as another starts. <c>Resilion.Http</c> uses this to
    /// dispose a discarded <c>HttpResponseMessage</c> eagerly instead of at the end of the call.
    /// </para>
    /// <para>
    /// The answer is conservative. Among built-in strategies only hedging overlaps attempts, and
    /// only in parallel or latency mode or with a <c>HedgingDelayGenerator</c>; sequential hedging
    /// does not. A custom strategy cannot be inspected, so a pipeline containing one reports
    /// <see langword="true"/>. Pipelines composed with <c>AddPipeline</c> are included. Fixed when
    /// the pipeline is built.
    /// </para>
    /// </remarks>
    public bool MayRunAttemptsConcurrently { get; }

    internal Pipeline(PipelineComponent component, ResilienceContextPool? pool = null, string? name = null, PipelineTelemetry? telemetry = null)
    {
        _component = component;
        MayRunAttemptsConcurrently = component.MayRunAttemptsConcurrently;
        _pool = pool ?? ResilienceContextPool.Shared;
        _name = name;
        _telemetry = telemetry;
    }

    /// <summary>
    /// Gets a no-op pipeline that passes through to the user delegate without applying any strategies.
    /// Useful for testing and conditional composition.
    /// </summary>
    public static Pipeline Empty { get; } = new(PipelineComponent.Empty);

    /// <summary>
    /// Gets the list of internal components for pipeline composition via <c>AddPipeline</c>.
    /// </summary>
    internal PipelineComponent Component => _component;

    /// <summary>
    /// Gets the optional name of this pipeline, used in telemetry and diagnostics.
    /// </summary>
    public string? Name => _name;

    /// <summary>
    /// Creates a pipeline by configuring strategies on a builder.
    /// </summary>
    /// <param name="configure">A delegate that adds strategies to the builder.</param>
    /// <returns>A configured, immutable <see cref="Pipeline"/>.</returns>
    public static Pipeline Create(Action<PipelineBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new PipelineBuilder();
        configure(builder);
        return builder.Build();
    }

    /// <summary>
    /// Creates a typed pipeline by configuring strategies on a builder.
    /// </summary>
    /// <typeparam name="TResult">The result type for the pipeline.</typeparam>
    /// <param name="configure">A delegate that adds strategies to the builder.</param>
    /// <returns>A configured, immutable <see cref="Pipeline{TResult}"/>.</returns>
    public static Pipeline<TResult> Create<TResult>(Action<PipelineBuilder<TResult>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new PipelineBuilder<TResult>();
        configure(builder);
        return builder.Build();
    }

    // ──────────────────────────────────────────────────────────────────
    // Async execution
    // ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Executes an async operation through the pipeline with a state parameter to avoid closure allocations.
    /// </summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <typeparam name="TState">The type of the state passed to the callback.</typeparam>
    /// <param name="action">The operation to execute. Use a <c>static</c> lambda with <paramref name="state"/> to avoid closure allocations.</param>
    /// <param name="state">State passed to the callback.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>The result of the operation.</returns>
    public async ValueTask<TResult> ExecuteAsync<TResult, TState>(
        Func<TState, CancellationToken, ValueTask<TResult>> action,
        TState state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var context = _pool.Rent(cancellationToken);
        try
        {
            // Set pipeline name in context for telemetry correlation
            context.PipelineName = _name;
            context.Telemetry = _telemetry;

            var outcome = await PipelineComponent.RunAsync<TResult>(
                _component,
                async ctx =>
                {
                    try
                    {
                        var result = await action(state, ctx.CancellationToken).ConfigureAwait(ctx.ContinueOnCapturedContext);
                        return Outcome<TResult>.FromResult(result);
                    }
                    catch (Exception ex)
                    {
                        return Outcome<TResult>.FromException(ex);
                    }
                },
                context).ConfigureAwait(context.ContinueOnCapturedContext);

            return outcome.ThrowIfFailed();
        }
        finally
        {
            _pool.Return(context);
        }
    }

    /// <summary>
    /// Executes an async operation through the pipeline.
    /// </summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="action">The operation to execute.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>The result of the operation.</returns>
    public ValueTask<TResult> ExecuteAsync<TResult>(
        Func<CancellationToken, ValueTask<TResult>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return ExecuteAsync(
            static (act, ct) => act(ct),
            action,
            cancellationToken);
    }

    /// <summary>
    /// Executes an async void operation through the pipeline.
    /// </summary>
    /// <param name="action">The operation to execute.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    public async ValueTask ExecuteAsync(
        Func<CancellationToken, ValueTask> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var context = _pool.Rent(cancellationToken);
        try
        {
            // Set pipeline name in context for telemetry correlation
            context.PipelineName = _name;
            context.Telemetry = _telemetry;

            var outcome = await PipelineComponent.RunAsync<VoidResult>(
                _component,
                async ctx =>
                {
                    try
                    {
                        await action(ctx.CancellationToken).ConfigureAwait(ctx.ContinueOnCapturedContext);
                        return Outcome<VoidResult>.FromResult(VoidResult.Instance);
                    }
                    catch (Exception ex)
                    {
                        return Outcome<VoidResult>.FromException(ex);
                    }
                },
                context).ConfigureAwait(context.ContinueOnCapturedContext);

            outcome.ThrowIfFailed();
        }
        finally
        {
            _pool.Return(context);
        }
    }

    /// <summary>
    /// Executes an async operation and returns the <see cref="Outcome{TResult}"/> without rethrowing.
    /// For advanced scenarios where you want to inspect the outcome without exception handling.
    /// </summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <typeparam name="TState">The type of the state passed to the callback.</typeparam>
    /// <param name="action">The operation to execute.</param>
    /// <param name="state">State passed to the callback.</param>
    /// <param name="context">The execution context (not pooled — caller manages lifetime).</param>
    /// <returns>The outcome of the operation.</returns>
    public ValueTask<Outcome<TResult>> ExecuteOutcomeAsync<TResult, TState>(
        Func<TState, ResilienceContext, ValueTask<Outcome<TResult>>> action,
        TState state,
        ResilienceContext context)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(context);
        context.PipelineName = _name;
        context.Telemetry = _telemetry;

        // The context is caller-owned and may outlive this call, so release the terminal slot
        // when this call took it and finished synchronously. If it suspended, the slot is left
        // set; a later execution on this context then sees it occupied and takes the closure-based
        // chain — correct, just without the #4 saving. Clearing it on asynchronous completion
        // would need an async wrapper, which allocates on every call that suspends — every real
        // request through Resilion.Http's handler, which uses this method and returns the context
        // to the pool (clearing the slot) anyway.
        var ownsSlot = context.ChainTerminal is null;
        var task = PipelineComponent.RunAsync(_component, ctx => action(state, ctx), context);
        if (ownsSlot && task.IsCompleted)
        {
            context.ChainTerminal = null;
        }

        return task;
    }

    // ──────────────────────────────────────────────────────────────────
    // Sync execution
    // ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Executes a synchronous operation through the pipeline with a state parameter to avoid closure allocations.
    /// </summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <typeparam name="TState">The type of the state passed to the callback.</typeparam>
    /// <param name="action">The operation to execute. Use a <c>static</c> lambda with <paramref name="state"/> to avoid closure allocations.</param>
    /// <param name="state">State passed to the callback.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>The result of the operation.</returns>
    public TResult Execute<TResult, TState>(
        Func<TState, CancellationToken, TResult> action,
        TState state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        var context = _pool.Rent(cancellationToken);
        context.IsSynchronous = true;
        // Set pipeline name in context for telemetry correlation
        context.PipelineName = _name;
        context.Telemetry = _telemetry;
        try
        {
            var outcome = PipelineComponent.Run<TResult>(
                _component,
                ctx =>
                {
                    try
                    {
                        var result = action(state, ctx.CancellationToken);
                        return Outcome<TResult>.FromResult(result);
                    }
                    catch (Exception ex)
                    {
                        return Outcome<TResult>.FromException(ex);
                    }
                },
                context);

            return outcome.ThrowIfFailed();
        }
        finally
        {
            _pool.Return(context);
        }
    }

    /// <summary>
    /// Executes a synchronous operation through the pipeline.
    /// </summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="action">The operation to execute.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    /// <returns>The result of the operation.</returns>
    public TResult Execute<TResult>(
        Func<CancellationToken, TResult> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Execute(static (act, ct) => act(ct), action, cancellationToken);
    }

    /// <summary>
    /// Executes a synchronous void operation through the pipeline.
    /// </summary>
    /// <param name="action">The operation to execute.</param>
    /// <param name="cancellationToken">Cancellation token for the operation.</param>
    public void Execute(
        Action<CancellationToken> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        Execute(
            static (act, ct) =>
            {
                act(ct);
                return VoidResult.Instance;
            },
            action,
            cancellationToken);
    }

    /// <summary>
    /// Executes a synchronous operation and returns the <see cref="Outcome{TResult}"/> without
    /// rethrowing. The synchronous counterpart of
    /// <see cref="ExecuteOutcomeAsync{TResult, TState}"/>.
    /// </summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <typeparam name="TState">The type of the state passed to the callback.</typeparam>
    /// <param name="action">
    /// The operation to execute. It reports failure by returning
    /// <see cref="Outcome{TResult}.FromException(Exception)"/>; an exception it throws instead is
    /// not captured and propagates to the caller, exactly as on the asynchronous path.
    /// </param>
    /// <param name="state">State passed to the callback.</param>
    /// <param name="context">The execution context (not pooled — caller manages lifetime).</param>
    /// <returns>
    /// The outcome of the operation. A failed outcome is returned, not thrown; call
    /// <see cref="Outcome{TResult}.ThrowIfFailed"/> to rethrow it.
    /// </returns>
    /// <remarks>
    /// Every strategy runs on its synchronous path, with the same limits as <c>Execute</c>: sync
    /// hedging is sequential-only and throws for parallel and latency modes. The context is
    /// neither rented nor returned here; as with
    /// <see cref="ExecuteOutcomeAsync{TResult, TState}"/>, the caller owns it — typically renting
    /// it from <see cref="ResilienceContextPool"/> and returning it afterwards.
    /// </remarks>
    public Outcome<TResult> ExecuteOutcome<TResult, TState>(
        Func<TState, ResilienceContext, Outcome<TResult>> action,
        TState state,
        ResilienceContext context)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(context);
        context.PipelineName = _name;
        context.Telemetry = _telemetry;

        // Marked synchronous like Execute's pooled context, but restored afterwards: this context
        // is caller-owned and may be handed to ExecuteOutcomeAsync next without a pool round trip.
        var wasSynchronous = context.IsSynchronous;
        var ownsSlot = context.ChainTerminal is null;
        context.IsSynchronous = true;
        try
        {
            return PipelineComponent.Run(_component, ctx => action(state, ctx), context);
        }
        finally
        {
            context.IsSynchronous = wasSynchronous;
            if (ownsSlot)
            {
                context.ChainTerminal = null;
            }
        }
    }

    private int _disposed;

    /// <inheritdoc />
    /// <remarks>
    /// Idempotent: the second and later calls are no-ops. A pipeline can legitimately be reached
    /// by two owners — the DI container disposes a keyed singleton, and
    /// <c>ResiliencePipelineRegistry</c> disposes every pipeline it created — so without this
    /// guard the same instance is disposed twice. That is harmless while no strategy holds a
    /// resource, and a real bug the day one does.
    /// </remarks>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _component.Dispose();
    }

    /// <inheritdoc />
    /// <remarks>Idempotent, for the same reason as <see cref="Dispose"/>.</remarks>
    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        return _component.DisposeAsync();
    }
}

/// <summary>
/// Internal sentinel type for void pipeline executions.
/// </summary>
internal readonly struct VoidResult
{
    internal static readonly VoidResult Instance = default;
}
