namespace Resilion.Http.Tests;

/// <summary>
/// A context that never runs posted work. Any continuation that captures it is lost, so code whose
/// continuation is posted here can never complete — which is exactly the deadlock a WPF or
/// WinForms caller would hit when a synchronous path blocks on asynchronous code.
/// </summary>
/// <remarks>A copy of the core test suite's helper; the test projects share no code.</remarks>
internal sealed class DeadEndSynchronizationContext : SynchronizationContext
{
    private int _posts;

    internal int Posts => Volatile.Read(ref _posts);

    public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref _posts);

    public override void Send(SendOrPostCallback d, object? state) => Interlocked.Increment(ref _posts);
}

internal static class SyncContextTestSupport
{
    /// <summary>
    /// Runs <paramref name="body"/> on a dedicated thread with <paramref name="context"/>
    /// installed, and reports whether it finished within <paramref name="timeout"/> — so a
    /// deadlock fails the test instead of hanging the run.
    /// </summary>
    internal static (bool Completed, T? Result, Exception? Error) RunOnContext<T>(
        SynchronizationContext context,
        Func<T> body,
        TimeSpan timeout)
    {
        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            try { result = body(); }
            catch (Exception ex) { error = ex; }
        })
        { IsBackground = true };

        thread.Start();
        return (thread.Join(timeout), result, error);
    }
}
