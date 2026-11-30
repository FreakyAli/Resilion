using Microsoft.Extensions.Time.Testing;
using Resilion.Internal;
using Xunit;

namespace Resilion.Tests;

/// <summary>
/// Synchronous delays honour <see cref="TimeProvider"/> (future-plans #9). Each test blocks a
/// dedicated thread and drives it from the test thread, so a hang fails by timeout, not forever.
/// </summary>
public class SyncDelayTests
{
    private static readonly TimeSpan OneHour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(10);

    private static (Thread Thread, Func<Exception?> Error) Start(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ex; }
        })
        { IsBackground = true };
        thread.Start();
        return (thread, () => error);
    }

    /// <summary>
    /// Advances the fake clock until the thread finishes. A single Advance could land before the
    /// blocked thread has created its timer, so keep nudging; extra advances are harmless.
    /// </summary>
    private static bool AdvanceUntilDone(FakeTimeProvider time, Thread thread, TimeSpan step)
    {
        var deadline = DateTime.UtcNow + Generous;
        while (!thread.Join(TimeSpan.FromMilliseconds(10)))
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            time.Advance(step);
        }

        return true;
    }

    [Fact]
    public void FakeClock_BlocksUntilAdvanced()
    {
        var time = new FakeTimeProvider();
        var (thread, error) = Start(() => SyncDelay.Wait(time, OneHour, CancellationToken.None));

        // Not advanced: an hour of fake time cannot pass on its own.
        Assert.False(thread.Join(TimeSpan.FromMilliseconds(200)), "Returned before the fake clock moved.");

        Assert.True(AdvanceUntilDone(time, thread, OneHour), "Did not return after the fake clock passed the delay.");
        Assert.Null(error());
    }

    [Fact]
    public void FakeClock_CancellationInterruptsTheWait()
    {
        var time = new FakeTimeProvider();
        using var cts = new CancellationTokenSource();
        var (thread, error) = Start(() => SyncDelay.Wait(time, OneHour, cts.Token));

        Assert.False(thread.Join(TimeSpan.FromMilliseconds(100)));
        cts.Cancel();

        Assert.True(thread.Join(Generous), "Cancellation did not interrupt the wait.");
        var ex = Assert.IsAssignableFrom<OperationCanceledException>(error());
        Assert.Equal(cts.Token, ex.CancellationToken);
    }

    [Fact]
    public void FakeClock_AlreadyCancelled_ThrowsWithoutWaiting()
    {
        var time = new FakeTimeProvider();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => SyncDelay.Wait(time, OneHour, cts.Token));
    }

    [Fact]
    public void SystemClock_StillWaitsAndStillCancels()
    {
        var started = DateTime.UtcNow;
        SyncDelay.Wait(TimeProvider.System, TimeSpan.FromMilliseconds(50), CancellationToken.None);
        Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(30));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(
            () => SyncDelay.Wait(TimeProvider.System, OneHour, cts.Token));
    }

    [Fact]
    public void SystemClock_AllocatesNothing()
    {
        // The fast path must stay exactly what it was: no timer, no event.
        SyncDelay.Wait(TimeProvider.System, TimeSpan.FromTicks(1), CancellationToken.None);   // warm-up

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            SyncDelay.Wait(TimeProvider.System, TimeSpan.FromTicks(1), CancellationToken.None);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // ── End to end: sync retry is now fake-clock driven ──────────

    [Fact]
    public void SyncRetry_DelayIsDrivenByTheBuildersTimeProvider()
    {
        var time = new FakeTimeProvider();
        var calls = 0;
        var pipeline = Pipeline.Create(b =>
        {
            b.TimeProvider = time;
            b.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 1,
                Delay = RetryDelay.Constant(OneHour),
                UseJitter = false,
            });
        });

        string? result = null;
        var (thread, error) = Start(() => result = pipeline.Execute(_ =>
            ++calls == 1 ? throw new InvalidOperationException() : "ok"));

        Assert.False(thread.Join(TimeSpan.FromMilliseconds(200)), "Retried before the fake hour passed.");
        Assert.True(AdvanceUntilDone(time, thread, OneHour));
        Assert.Null(error());
        Assert.Equal("ok", result);
        Assert.Equal(2, calls);
    }
}
