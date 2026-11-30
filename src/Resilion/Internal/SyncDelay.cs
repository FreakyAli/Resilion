namespace Resilion.Internal;

/// <summary>
/// Blocks the calling thread for a delay measured by a <see cref="TimeProvider"/>, staying
/// responsive to cancellation. The synchronous counterpart of
/// <c>Task.Delay(delay, timeProvider, token)</c>, and the only way the sync paths wait.
/// </summary>
/// <remarks>
/// <para>
/// With the system clock this is exactly what the sync paths always did:
/// <c>CancellationToken.WaitHandle.WaitOne</c>, which allocates nothing (a non-cancellable token
/// uses a static never-signalled event; a cancellable one allocates its handle once per
/// <see cref="CancellationTokenSource"/>). That path is kept byte for byte.
/// </para>
/// <para>
/// Any other provider — <c>FakeTimeProvider</c> in tests, or a custom clock — is honoured by
/// creating the delay's timer from it and blocking until that timer fires or the token is
/// cancelled. Before this, every synchronous delay bypassed the configured provider, so no sync
/// timing could be driven by a fake clock (future-plans #9).
/// </para>
/// </remarks>
internal static class SyncDelay
{
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    internal static void Wait(TimeProvider timeProvider, TimeSpan delay, CancellationToken cancellationToken)
    {
        if (ReferenceEquals(timeProvider, TimeProvider.System))
        {
            cancellationToken.WaitHandle.WaitOne(delay);
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        // Matches the system-clock path for a zero delay: observe cancellation, then return,
        // without creating a timer whose zero due time a custom provider may not fire until
        // the clock is next advanced.
        cancellationToken.ThrowIfCancellationRequested();
        if (delay == TimeSpan.Zero)
        {
            return;
        }

        // Deliberately not disposed: ITimer.Dispose does not wait for a callback already in
        // flight, so disposing the event could race a late Set into ObjectDisposedException on a
        // timer thread. A ManualResetEventSlim that is never asked for its WaitHandle holds no
        // kernel object, so leaving it to the GC costs nothing.
        var elapsed = new ManualResetEventSlim(initialState: false);

        using var timer = timeProvider.CreateTimer(
            static state => ((ManualResetEventSlim)state!).Set(),
            elapsed,
            delay,
            Timeout.InfiniteTimeSpan);

        // Throws OperationCanceledException carrying the token if it is cancelled first — the same
        // exception the system-clock path produces through ThrowIfCancellationRequested.
        elapsed.Wait(cancellationToken);

        // Wait returns normally if the timer won a race with cancellation; the system-clock path
        // throws in that case, so check again to keep the two paths identical.
        cancellationToken.ThrowIfCancellationRequested();
    }
}
