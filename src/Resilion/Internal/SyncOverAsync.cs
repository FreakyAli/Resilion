namespace Resilion.Internal;

/// <summary>
/// Runs asynchronous user code to completion on a synchronous execution path, without the
/// deadlocks that blocking on it naively would cause. The one place that logic lives: both event
/// handlers (<see cref="ResilienceEventHandlerExtensions.InvokeSync{TArgs}"/>) and asynchronous
/// fallback factories go through it.
/// </summary>
/// <remarks>
/// <para>
/// Work that completes synchronously runs inline on the calling thread: no thread hop, no
/// blocking, no allocation. That is the common case and it stays free.
/// </para>
/// <para>
/// Work that actually suspends has to be waited on, and waiting on the calling thread while a
/// <see cref="SynchronizationContext"/> is installed is the classic deadlock: the continuation is
/// posted back to the very thread that is blocked waiting for it. The context is therefore
/// cleared for the duration of the call, so continuations resume on the thread pool instead.
/// Clearing beats wrapping every call in <c>Task.Run</c>, which would push synchronous work onto
/// the pool for nothing.
/// </para>
/// <para>
/// Clearing cannot help under a non-default <see cref="TaskScheduler"/> (a single-threaded or
/// exclusive one): with no context, an <c>await</c> captures <see cref="TaskScheduler.Current"/>,
/// which is ambient task state. That case alone runs the work on the pool, where Default is the
/// scheduler.
/// </para>
/// <para>
/// No <see cref="CancellationToken"/> is passed to that <c>Task.Run</c>, deliberately. It could
/// only stop the work being <em>scheduled</em>, and the asynchronous execution paths invoke the
/// same user code without checking cancellation first; refusing to run it on this one branch
/// would make behaviour depend on the caller's scheduler.
/// </para>
/// </remarks>
internal static class SyncOverAsync
{
    /// <summary>
    /// Invokes <paramref name="start"/> with <paramref name="state"/> and blocks until the
    /// resulting task completes, returning its result or rethrowing its exception.
    /// </summary>
    internal static TResult Run<TState, TResult>(Func<TState, ValueTask<TResult>> start, TState state)
    {
        if (TaskScheduler.Current != TaskScheduler.Default)
        {
            return RunOnThreadPool(start, state);
        }

        var previous = SynchronizationContext.Current;
        if (previous is null)
        {
            // Nothing to deadlock against.
            return Wait(start(state));
        }

        SynchronizationContext.SetSynchronizationContext(null);
        try
        {
            return Wait(start(state));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static TResult Wait<TResult>(ValueTask<TResult> task)
        // A completed ValueTask can be read directly; an incomplete one may be backed by a
        // pooled IValueTaskSource, which must not be blocked on, so it goes through AsTask.
        => task.IsCompleted ? task.GetAwaiter().GetResult() : task.AsTask().GetAwaiter().GetResult();

    // A separate method so its closure is allocated only on this path: a lambda capturing Run's
    // parameters would allocate its display class at method entry, on every call, including the
    // zero-allocation inline path.
    private static TResult RunOnThreadPool<TState, TResult>(Func<TState, ValueTask<TResult>> start, TState state)
        => Task.Run(() => start(state).AsTask()).GetAwaiter().GetResult();
}
