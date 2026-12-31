using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Resilion.Tests;

/// <summary>
/// The pooled timeout's late-callback hazard — future-plans #5. <see cref="TimeoutSlot.OnTimer"/>
/// is called directly to stand in for a timer callback that was already in flight when the slot
/// was completed and re-armed, which no real timer can be made to do on demand.
/// </summary>
public class TimeoutSlotTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private static (FakeTimeProvider Time, TimeoutSlotPool Pool) Create()
    {
        var time = new FakeTimeProvider();
        return (time, new TimeoutSlotPool(time));
    }

    [Fact]
    public void LateCallbackFromAnEarlierArming_DoesNotCancelTheNextOne()
    {
        var (time, pool) = Create();
        using var _ = pool;
        var slot = new TimeoutSlot(time, pool, reusable: true);

        slot.Arm(Timeout);
        time.Advance(TimeSpan.FromSeconds(9));
        Assert.True(slot.TryComplete());

        // Re-armed at t=9s, so this arming is due at t=19s.
        slot.Arm(Timeout);
        time.Advance(TimeSpan.FromSeconds(2));

        // t=11s: past the first arming's due time, which is when its stale callback would run.
        slot.OnTimer();

        Assert.False(slot.Token.IsCancellationRequested);
        Assert.False(slot.WasTimeout);

        // The early callback re-armed the timer for the remaining 8 seconds, so the real
        // timeout still happens on time.
        time.Advance(TimeSpan.FromSeconds(8));

        Assert.True(slot.Token.IsCancellationRequested);
        Assert.True(slot.WasTimeout);
    }

    [Fact]
    public void CallerAlreadyCancelled_WinsOverALateCallbackBeforeTheRegistrationRuns()
    {
        var (time, pool) = Create();
        using var _ = pool;
        var slot = new TimeoutSlot(time, pool, reusable: true);

        slot.MarkArmed(TimeSpan.Zero, callerCancelled: true);

        // A late callback from an earlier arming, finding this zero timeout already elapsed.
        slot.OnTimer();

        Assert.True(slot.Token.IsCancellationRequested);
        Assert.False(slot.WasTimeout);
        Assert.False(slot.TryComplete());
    }

    [Fact]
    public void CallbackOnAnIdleSlot_DoesNothing()
    {
        var (time, pool) = Create();
        using var _ = pool;
        var slot = new TimeoutSlot(time, pool, reusable: true);

        slot.Arm(Timeout);
        Assert.True(slot.TryComplete());

        time.Advance(TimeSpan.FromSeconds(30));
        slot.OnTimer();

        Assert.False(slot.Token.IsCancellationRequested);
        Assert.False(slot.WasTimeout);
    }

    [Fact]
    public void TimedOutSlot_IsNotReusable()
    {
        var (time, pool) = Create();
        using var _ = pool;
        var slot = new TimeoutSlot(time, pool, reusable: true);

        slot.Arm(Timeout);
        time.Advance(Timeout);

        Assert.True(slot.WasTimeout);
        Assert.False(slot.TryComplete());
    }

    [Fact]
    public void CallerCancellation_IsRecordedAndWinsOverALaterTimeout()
    {
        var (time, pool) = Create();
        using var _ = pool;
        var slot = new TimeoutSlot(time, pool, reusable: true);

        slot.Arm(Timeout);
        slot.CancelByUser();
        time.Advance(Timeout);

        Assert.True(slot.Token.IsCancellationRequested);
        Assert.False(slot.WasTimeout);
        Assert.False(slot.TryComplete());
    }

    [Fact]
    public void CompletedSlot_IsReturnedAndRentedAgain()
    {
        using var pool = new TimeoutSlotPool(TimeProvider.System);

        var first = pool.Rent();
        first.Arm(Timeout);
        pool.Return(first);

        Assert.Same(first, pool.Rent());
    }

    [Fact]
    public void NonSystemProvider_GetsAFreshSlotEveryTime()
    {
        var (_, pool) = Create();
        using var __ = pool;

        var first = pool.Rent();
        first.Arm(Timeout);
        pool.Return(first);

        Assert.NotSame(first, pool.Rent());
    }

    [Fact]
    public void ParkedSlot_IsDisplacedByAnotherPoolsReturn_AndGoesBackToItsOwnPool()
    {
        using var a = new TimeoutSlotPool(TimeProvider.System);
        using var b = new TimeoutSlotPool(TimeProvider.System);

        var fromA = a.Rent();
        fromA.Arm(Timeout);
        a.Return(fromA);

        var fromB = b.Rent();
        fromB.Arm(Timeout);
        b.Return(fromB);

        // B's slot now has the thread's place; A's was moved to A's shared array, not lost.
        Assert.Same(fromB, b.Rent());
        Assert.Same(fromA, a.Rent());
    }

    [Fact]
    public void ParkedSlotOfADisposedPool_IsDisposedWhenFound()
    {
        var a = new TimeoutSlotPool(TimeProvider.System);
        using var b = new TimeoutSlotPool(TimeProvider.System);

        var fromA = a.Rent();
        fromA.Arm(Timeout);
        a.Return(fromA);
        a.Dispose();

        _ = b.Rent();

        Assert.Throws<ObjectDisposedException>(() => fromA.Token.WaitHandle);
    }

    [Fact]
    public async Task CustomProviderWhoseClockStandsStill_StillTimesOut()
    {
        // Timers fired by hand, GetTimestamp left at the real clock: the elapsed-time check used
        // for pooled slots would never let this fire.
        var time = new ManualTimerProvider();
        var pipeline = Pipeline.Create(b =>
        {
            b.TimeProvider = time;
            b.AddTimeout(Timeout);
        });

        var task = pipeline.ExecuteAsync(async ct =>
        {
            await Task.Delay(System.Threading.Timeout.Infinite, ct);
            return 1;
        });

        time.FireAll();

        await Assert.ThrowsAsync<TimeoutRejectedException>(() => task.AsTask());
    }

    [Fact]
    public async Task PooledTimer_DoesNotCarryTheExecutionContextOfTheCallThatCreatedIt()
    {
        var local = new AsyncLocal<string?>();
        var pipeline = Pipeline.Create(b => b.AddTimeout(TimeSpan.FromMilliseconds(50)));

        // Creates the slot, and its timer, while the async-local is set; the slot is then parked
        // on this thread.
        local.Value = "first call";
        pipeline.Execute(static _ => 1);
        local.Value = null;

        // Rented synchronously on the same thread, so it reuses that slot. Its cancellation runs on
        // the timer, and an unsafe registration sees whatever context the timer runs in.
        // The pipeline can finish before the observer runs, so wait for the value it records.
        var observed = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = pipeline.ExecuteAsync(async ct =>
        {
            ct.UnsafeRegister(_ => observed.TrySetResult(local.Value), null);
            await Task.Delay(System.Threading.Timeout.Infinite, ct);
            return 1;
        });

        await Assert.ThrowsAsync<TimeoutRejectedException>(() => task.AsTask());
        Assert.Null(await observed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task AlreadyCancelledCallerToken_WinsOverATimeoutThatFiresAtOnce()
    {
        // A timer that fires the moment it is started: had it started before the caller's
        // cancellation was registered, the timeout would have been recorded as the cause.
        var pipeline = Pipeline.Create(b =>
        {
            b.TimeProvider = new ImmediateTimerProvider();
            b.AddTimeout(Timeout);
        });

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => pipeline.ExecuteAsync(static ct =>
        {
            ct.ThrowIfCancellationRequested();
            return new ValueTask<int>(1);
        }, cts.Token).AsTask());

        Assert.IsType<OperationCanceledException>(ex);
    }

    /// <summary>A provider whose timers fire as soon as they are started.</summary>
    private sealed class ImmediateTimerProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            => new ImmediateTimer(callback, state);

        private sealed class ImmediateTimer(TimerCallback callback, object? state) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                if (dueTime != global::System.Threading.Timeout.InfiniteTimeSpan)
                {
                    callback(state);
                }

                return true;
            }

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => default;
        }
    }

    /// <summary>A provider whose timers fire only when told to, and whose clock is the real one.</summary>
    private sealed class ManualTimerProvider : TimeProvider
    {
        private readonly List<(TimerCallback Callback, object? State)> _timers = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_timers)
            {
                _timers.Add((callback, state));
            }

            return new NoopTimer();
        }

        public void FireAll()
        {
            List<(TimerCallback Callback, object? State)> timers;
            lock (_timers)
            {
                timers = [.. _timers];
            }

            foreach (var (callback, state) in timers)
            {
                callback(state);
            }
        }

        private sealed class NoopTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => default;
        }
    }

    [Fact]
    public async Task ReusedSlots_NeverTimeOutAnOperationThatFinishedInTime()
    {
        // Real timers, short timeout, many reuses: a late callback that cancelled the next arming
        // would surface here as a TimeoutRejectedException on an operation that took no time.
        var pipeline = Pipeline.Create(b => b.AddTimeout(TimeSpan.FromMilliseconds(200)));

        var tasks = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 5_000; i++)
            {
                Assert.Equal(1, await pipeline.ExecuteAsync(static ct => new ValueTask<int>(ct.IsCancellationRequested ? -1 : 1)));
                Assert.Equal(1, pipeline.Execute(static ct => ct.IsCancellationRequested ? -1 : 1));
            }
        }));

        await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task Pipeline_StillTimesOutAfterSlotsWereReused()
    {
        var time = new FakeTimeProvider();
        var pipeline = Pipeline.Create(b =>
        {
            b.TimeProvider = time;
            b.AddTimeout(Timeout);
        });

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(1, await pipeline.ExecuteAsync(static _ => new ValueTask<int>(1)));
        }

        var task = pipeline.ExecuteAsync(async ct =>
        {
            await Task.Delay(Timeout.Multiply(2), time, ct);
            return 1;
        });

        time.Advance(Timeout);

        await Assert.ThrowsAsync<TimeoutRejectedException>(() => task.AsTask());
    }
}
