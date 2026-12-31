namespace Resilion;

/// <summary>
/// Base class for proactive resilience strategies that work with any result type.
/// Timeout, RateLimiter, and exception-only Retry/CircuitBreaker inherit from this.
/// </summary>
/// <remarks>
/// <para>
/// The key distinction: <see cref="Strategy"/> is non-generic at the <em>class</em> level
/// but generic at the <em>method</em> level. A single Timeout instance can protect calls
/// returning <c>string</c>, <c>int</c>, <c>HttpResponseMessage</c>, or any other type.
/// </para>
/// <para>
/// For strategies that need to inspect or substitute result values (Fallback, Hedging,
/// result-based Retry), use <see cref="Strategy{TResult}"/> instead.
/// </para>
/// </remarks>
public abstract class Strategy : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// Whether this strategy may invoke its callback again while an earlier invocation is still
    /// running — overlapping attempts, as parallel hedging does.
    /// </summary>
    /// <remarks>
    /// Internal and conservative: a strategy defined outside the library cannot be inspected, so
    /// it is assumed to overlap. Every built-in strategy overrides this with what it actually does.
    /// Surfaced publicly as <see cref="Pipeline.MayRunAttemptsConcurrently"/>.
    /// </remarks>
    internal virtual bool MayInvokeCallbackConcurrently => true;

    /// <summary>
    /// Whether this strategy, as configured, refuses its synchronous path. Not the same as
    /// <see cref="MayInvokeCallbackConcurrently"/>: single-attempt hedging never overlaps, yet
    /// its synchronous path still refuses a finite delay or a generator.
    /// </summary>
    /// <remarks>
    /// False by default: a strategy that does not override <c>Execute</c> falls back to the
    /// asynchronous path, which runs outside a <see cref="SynchronizationContext"/>.
    /// </remarks>
    internal virtual bool RequiresAsyncExecution => false;

    /// <summary>
    /// Whether this strategy only ever invokes its callback with the context it received — or,
    /// for hedging, with per-attempt contexts it prepares itself — so the pre-composed chain can
    /// hand it a cached "next" delegate that reads the terminal from the context.
    /// </summary>
    /// <remarks>
    /// Conservative like <see cref="MayInvokeCallbackConcurrently"/>: a custom strategy may pass
    /// any context, so it gets a per-call closure as before (future-plans #4).
    /// </remarks>
    internal virtual bool PassesContextThrough => false;

    /// <summary>
    /// Executes the resilience logic around the given callback.
    /// </summary>
    /// <typeparam name="TResult">The result type of the operation.</typeparam>
    /// <param name="callback">The next strategy or user delegate to invoke.</param>
    /// <param name="context">The execution context carrying cancellation and properties.</param>
    /// <returns>The outcome of the execution.</returns>
    protected internal abstract ValueTask<Outcome<TResult>> ExecuteAsync<TResult>(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context);

    /// <summary>
    /// Executes the resilience logic synchronously around the given callback.
    /// </summary>
    /// <typeparam name="TResult">The result type of the operation.</typeparam>
    /// <param name="callback">The next strategy or user delegate to invoke.</param>
    /// <param name="context">The execution context carrying cancellation and properties.</param>
    /// <returns>The outcome of the execution.</returns>
    protected internal virtual Outcome<TResult> Execute<TResult>(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        // Default: delegate to async path synchronously. Strategies that support true sync
        // execution should override this method. All built-in strategies do; this default only
        // runs for custom strategies deriving from Strategy that haven't overridden Execute().
        if (SynchronizationContext.Current is not null)
        {
            throw new InvalidOperationException(
                $"'{GetType().Name}' does not override {nameof(Execute)}() and cannot be used " +
                "synchronously while a SynchronizationContext is present (WPF, WinForms, legacy " +
                $"ASP.NET) — blocking here could deadlock. Override {nameof(Execute)}() with a " +
                $"true synchronous implementation, or call {nameof(ExecuteAsync)}() instead.");
        }

        return ExecuteAsync<TResult>(
            ctx => new ValueTask<Outcome<TResult>>(callback(ctx)),
            context).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public virtual void Dispose()
    {
    }

    /// <summary>
    /// Asynchronously disposes this strategy. The default implementation calls <see cref="Dispose"/>.
    /// Override this when a strategy holds async-disposable resources.
    /// </summary>
    public virtual ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }
}

/// <summary>
/// Base class for reactive resilience strategies bound to a specific result type <typeparamref name="TResult"/>.
/// Fallback, Hedging, and result-based Retry/CircuitBreaker inherit from this.
/// </summary>
/// <typeparam name="TResult">The result type this strategy operates on.</typeparam>
/// <remarks>
/// <para>
/// The key distinction: <see cref="Strategy{TResult}"/> fixes the result type at the <em>class</em> level.
/// A <c>Strategy&lt;HttpResponseMessage&gt;</c> can inspect status codes and substitute fallback responses.
/// </para>
/// <para>
/// For strategies that don't need to inspect results (Timeout, RateLimiter), use <see cref="Strategy"/> instead.
/// </para>
/// </remarks>
public abstract class Strategy<TResult> : IDisposable, IAsyncDisposable
{
    /// <summary>
    /// Whether this strategy may invoke its callback again while an earlier invocation is still
    /// running — overlapping attempts, as parallel hedging does.
    /// </summary>
    /// <remarks>
    /// Internal and conservative: a strategy defined outside the library cannot be inspected, so
    /// it is assumed to overlap. Every built-in strategy overrides this with what it actually does.
    /// Surfaced publicly as <see cref="Pipeline.MayRunAttemptsConcurrently"/>.
    /// </remarks>
    internal virtual bool MayInvokeCallbackConcurrently => true;

    /// <summary>
    /// Whether this strategy, as configured, refuses its synchronous path. Not the same as
    /// <see cref="MayInvokeCallbackConcurrently"/>: single-attempt hedging never overlaps, yet
    /// its synchronous path still refuses a finite delay or a generator.
    /// </summary>
    /// <remarks>
    /// False by default: a strategy that does not override <c>Execute</c> falls back to the
    /// asynchronous path, which runs outside a <see cref="SynchronizationContext"/>.
    /// </remarks>
    internal virtual bool RequiresAsyncExecution => false;

    /// <summary>
    /// Whether this strategy only ever invokes its callback with the context it received — or,
    /// for hedging, with per-attempt contexts it prepares itself — so the pre-composed chain can
    /// hand it a cached "next" delegate that reads the terminal from the context.
    /// </summary>
    /// <remarks>
    /// Conservative like <see cref="MayInvokeCallbackConcurrently"/>: a custom strategy may pass
    /// any context, so it gets a per-call closure as before (future-plans #4).
    /// </remarks>
    internal virtual bool PassesContextThrough => false;

    /// <summary>
    /// Executes the resilience logic around the given callback.
    /// </summary>
    /// <param name="callback">The next strategy or user delegate to invoke.</param>
    /// <param name="context">The execution context carrying cancellation and properties.</param>
    /// <returns>The outcome of the execution.</returns>
    protected internal abstract ValueTask<Outcome<TResult>> ExecuteAsync(
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback,
        ResilienceContext context);

    /// <summary>
    /// Executes the resilience logic synchronously around the given callback.
    /// </summary>
    /// <param name="callback">The next strategy or user delegate to invoke.</param>
    /// <param name="context">The execution context carrying cancellation and properties.</param>
    /// <returns>The outcome of the execution.</returns>
    protected internal virtual Outcome<TResult> Execute(
        Func<ResilienceContext, Outcome<TResult>> callback,
        ResilienceContext context)
    {
        // Default: delegate to async path synchronously. Strategies that support true sync
        // execution should override this method. All built-in strategies do; this default only
        // runs for custom strategies deriving from Strategy<TResult> that haven't overridden Execute().
        if (SynchronizationContext.Current is not null)
        {
            throw new InvalidOperationException(
                $"'{GetType().Name}' does not override {nameof(Execute)}() and cannot be used " +
                "synchronously while a SynchronizationContext is present (WPF, WinForms, legacy " +
                $"ASP.NET) — blocking here could deadlock. Override {nameof(Execute)}() with a " +
                $"true synchronous implementation, or call {nameof(ExecuteAsync)}() instead.");
        }

        return ExecuteAsync(
            ctx => new ValueTask<Outcome<TResult>>(callback(ctx)),
            context).GetAwaiter().GetResult();
    }

    /// <inheritdoc />
    public virtual void Dispose()
    {
    }

    /// <summary>
    /// Asynchronously disposes this strategy. The default implementation calls <see cref="Dispose"/>.
    /// Override this when a strategy holds async-disposable resources.
    /// </summary>
    public virtual ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }
}
