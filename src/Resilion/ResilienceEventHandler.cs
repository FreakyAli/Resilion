namespace Resilion;

/// <summary>
/// A strategy event callback. Returns <see cref="ValueTask"/> so one property can accept both a
/// synchronous and an asynchronous handler.
/// </summary>
/// <typeparam name="TArgs">The event arguments type (typically a readonly record struct).</typeparam>
/// <remarks>
/// <para>
/// A synchronous handler returns <c>default</c> and costs nothing: a completed
/// <see cref="ValueTask"/> is a struct, so it allocates no more than an <see cref="Action{T}"/>
/// would. Only a handler that genuinely suspends allocates, and that is unavoidable.
/// </para>
/// <example>
/// <code>
/// // Synchronous — the common case.
/// OnRetry = e => { logger.LogWarning("Retry {Attempt}", e.AttemptNumber); return default; }
///
/// // Asynchronous.
/// OnRetry = async e => await telemetry.TrackAsync(e)
///
/// // A method group works too.
/// OnRetry = LogRetry;
/// </code>
/// </example>
/// <para>
/// This was a wrapper struct with implicit conversions from <see cref="Action{T}"/> and
/// <c>Func&lt;TArgs, ValueTask&gt;</c> before 1.0. It let a synchronous handler skip the
/// <c>return default</c>, but a struct is not a delegate type, so C# would not convert a bare
/// lambda (<c>CS1660</c>) or a method group (<c>CS0428</c>) to it — every callback had to be
/// written as <c>new Action&lt;TArgs&gt;(e =&gt; ...)</c>. The wrapper was also documented as
/// avoiding <c>ValueTask</c> wrapping; measurement showed both shapes allocate 0 B/op for a
/// synchronous handler, so it was buying syntax, not speed, and charging a compiler error for it.
/// </para>
/// </remarks>
/// <param name="args">The event arguments.</param>
/// <returns>A <see cref="ValueTask"/> that completes when the handler is done.</returns>
public delegate ValueTask ResilienceEventHandler<TArgs>(TArgs args);

/// <summary>
/// Invocation helpers for <see cref="ResilienceEventHandler{TArgs}"/>.
/// </summary>
public static class ResilienceEventHandlerExtensions
{
    /// <summary>
    /// Runs a handler to completion on the calling thread, for a synchronous execution path.
    /// </summary>
    /// <typeparam name="TArgs">The event arguments type.</typeparam>
    /// <param name="handler">The handler to run.</param>
    /// <param name="args">The event arguments.</param>
    /// <remarks>
    /// <para>
    /// This is what every built-in strategy's <c>Execute</c> uses to invoke a user's callback, and
    /// it is public so a custom strategy can do the same. Calling
    /// <c>handler(args).GetAwaiter().GetResult()</c> instead deadlocks when the handler awaits
    /// under a WPF, WinForms or legacy ASP.NET <see cref="SynchronizationContext"/>, or under a
    /// single-threaded <see cref="TaskScheduler"/>: its continuation is queued to the very thread
    /// that is blocked waiting for it.
    /// </para>
    /// <para>
    /// A handler that completes synchronously — one that returns <c>default</c> — runs inline with
    /// no thread hop and no allocation. One that suspends runs with the
    /// <see cref="SynchronizationContext"/> cleared, so its continuations resume on the thread
    /// pool; only under a non-default <see cref="TaskScheduler"/>, where clearing cannot help, is
    /// it run on the pool from the start. The caller's context is restored afterwards. An
    /// exception from the handler propagates to the caller.
    /// </para>
    /// <para>
    /// On an asynchronous path, just <c>await handler(args)</c>.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="handler"/> is <c>null</c>.</exception>
    public static void InvokeSync<TArgs>(this ResilienceEventHandler<TArgs> handler, TArgs args)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Internal.SyncOverAsync.Run(
            static s => AsCompletion(s.Handler(s.Args)),
            (Handler: handler, Args: args));
    }

    // Adapts the handler's non-generic ValueTask to the ValueTask<T> SyncOverAsync works with.
    // A successfully completed task maps to a completed ValueTask<bool> — a struct, so the inline
    // path stays allocation-free. Anything else (pending or faulted) is awaited, which preserves
    // the handler's own exception for the caller.
    private static ValueTask<bool> AsCompletion(ValueTask task)
    {
        return task.IsCompletedSuccessfully ? new ValueTask<bool>(true) : Await(task);

        static async ValueTask<bool> Await(ValueTask pending)
        {
            await pending.ConfigureAwait(false);
            return true;
        }
    }
}
