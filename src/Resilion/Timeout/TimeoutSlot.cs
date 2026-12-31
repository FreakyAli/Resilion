namespace Resilion;

/// <summary>
/// One timeout: a <see cref="CancellationTokenSource"/> and an <see cref="ITimer"/>, armed per
/// execution. With <see cref="TimeProvider.System"/> it is reusable and returned to a
/// <see cref="TimeoutSlotPool"/> when the execution ends without the timeout or the caller's token
/// firing (future-plans #5); with any other provider it serves one execution and is disposed.
/// </summary>
/// <remarks>
/// <strong>The late-callback hazard.</strong> <see cref="ITimer"/> cannot wait for a callback
/// already in flight, so one execution's timer callback can run after a reusable slot was returned
/// and re-armed for the next. Its state is this slot, fixed at creation, so it cannot tell which
/// arming it belongs to. It does not need to: under <see cref="_gate"/>, the callback compares the
/// time elapsed since the <em>current</em> arming with the current timeout. A late callback from an
/// earlier arming is early for the current one, so it re-arms the timer for the time remaining
/// and cancels nothing. A legitimate callback that the timer queue's coarse clock delivers a
/// little early is treated the same way and simply fires again. Only a callback that finds the
/// current timeout fully elapsed cancels.
/// <para>
/// That check trusts <see cref="TimeProvider.GetTimestamp"/> to advance with the provider's
/// timers, which only <see cref="TimeProvider.System"/> is known to do. A custom provider may fire
/// timers by hand while its timestamps stand still, and the check would then never let a timeout
/// fire. So only system slots are reused; any other provider gets a fresh slot per execution,
/// which has no earlier arming to be confused with and cancels as soon as its timer fires.
/// </para>
/// <para>
/// Arming writes the fields under the same lock, so a callback either sees the slot idle or sees
/// a complete arming and computes its remaining time from it. A re-arm racing completion is
/// harmless: an idle slot ignores the callback, and the next arming recomputes from its own fields.
/// </para>
/// <para>
/// <strong>Execution context.</strong> A reusable slot's timer is created with execution-context
/// flow suppressed. It outlives the execution that created it, and capturing that execution's
/// async-locals — its <c>Activity.Current</c> among them — would keep them alive and run every
/// later timeout's cancellation inside them.
/// </para>
/// <para>
/// <strong>Cancellation cause.</strong> The first of timeout, caller cancellation and completion
/// to move <see cref="_state"/> away from <c>Armed</c> wins, by compare-and-swap, and it is recorded
/// before the token is cancelled, so whoever observes the cancellation can already read why.
/// </para>
/// </remarks>
internal sealed class TimeoutSlot : IDisposable
{
    private const int Idle = 0;
    private const int Armed = 1;
    private const int TimedOut = 2;
    private const int UserCancelled = 3;

    private readonly object _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly bool _reusable;
    private readonly ITimer _timer;
    private readonly CancellationTokenSource _cts = new();

    private int _state;
    private long _armedAt;
    private TimeSpan _timeout;

    internal TimeoutSlot(TimeProvider timeProvider, TimeoutSlotPool owner, bool reusable)
    {
        _timeProvider = timeProvider;
        _reusable = reusable;
        Owner = owner;

        var suppress = reusable && !ExecutionContext.IsFlowSuppressed();
        var flow = suppress ? ExecutionContext.SuppressFlow() : default;
        try
        {
            _timer = timeProvider.CreateTimer(
                static s => ((TimeoutSlot)s!).OnTimer(),
                this,
                System.Threading.Timeout.InfiniteTimeSpan,
                System.Threading.Timeout.InfiniteTimeSpan);
        }
        finally
        {
            if (suppress)
            {
                flow.Undo();
            }
        }
    }

    internal TimeoutSlotPool Owner { get; }

    internal CancellationToken Token => _cts.Token;

    internal long ArmedAt => _armedAt;

    internal bool WasTimeout => Volatile.Read(ref _state) == TimedOut;

    internal void Arm(TimeSpan timeout)
    {
        MarkArmed(timeout, callerCancelled: false);
        StartTimer();
    }

    /// <summary>
    /// Starts an execution without starting its timer, so the caller's cancellation can be
    /// registered first.
    /// </summary>
    /// <param name="timeout">The timeout for this execution.</param>
    /// <param name="callerCancelled">
    /// Whether the caller's token is already cancelled. If so, the caller's cancellation is
    /// recorded here, under <see cref="_gate"/>, so it wins even against a late timer callback
    /// from a reused slot's earlier arming, which could otherwise claim the slot before the
    /// caller's registration runs.
    /// </param>
    internal void MarkArmed(TimeSpan timeout, bool callerCancelled)
    {
        lock (_gate)
        {
            _timeout = timeout;
            _armedAt = _timeProvider.GetTimestamp();
            Volatile.Write(ref _state, callerCancelled ? UserCancelled : Armed);
        }

        if (callerCancelled)
        {
            // Nothing has seen the token yet, so no callback of anyone else's can run here.
            _cts.Cancel();
        }
    }

    /// <summary>Starts the timer for the timeout given to <see cref="MarkArmed"/>.</summary>
    internal void StartTimer() => _timer.Change(_timeout, System.Threading.Timeout.InfiniteTimeSpan);

    /// <summary>The caller's token was cancelled.</summary>
    internal void CancelByUser()
    {
        if (Interlocked.CompareExchange(ref _state, UserCancelled, Armed) == Armed)
        {
            _cts.Cancel();
        }
    }

    /// <summary>
    /// Ends the execution. Returns <see langword="true"/> if neither the timeout nor the caller
    /// cancelled it, which is the only state in which the slot may be reused.
    /// </summary>
    /// <remarks>
    /// The timer is left armed: disarming costs a timer-queue operation per execution, and a
    /// callback that finds the slot idle does nothing. The next <see cref="Arm"/> re-arms it.
    /// </remarks>
    internal bool TryComplete() => Interlocked.CompareExchange(ref _state, Idle, Armed) == Armed;

    /// <summary>Resets the token source for the next execution.</summary>
    internal bool TryReset() => _cts.TryReset();

    /// <summary>The timer callback. Internal so tests can stand in for a late one.</summary>
    internal void OnTimer()
    {
        lock (_gate)
        {
            if (Volatile.Read(ref _state) != Armed)
            {
                return;
            }

            if (_reusable)
            {
                var elapsed = _timeProvider.GetElapsedTime(_armedAt);
                if (elapsed < _timeout)
                {
                    _timer.Change(_timeout - elapsed, System.Threading.Timeout.InfiniteTimeSpan);
                    return;
                }
            }

            if (Interlocked.CompareExchange(ref _state, TimedOut, Armed) != Armed)
            {
                return;
            }
        }

        try
        {
            _cts.Cancel();
        }
        catch
        {
            // Cancel runs the token's callbacks synchronously and can throw if one does. This is a
            // timer thread; the cancellation has already been requested, so suppress.
        }
    }

    public void Dispose()
    {
        _timer.Dispose();
        _cts.Dispose();
    }
}

/// <summary>
/// The timeout slots of one timeout strategy, which owns the time provider every slot's timer is
/// created from.
/// </summary>
/// <remarks>
/// Only <see cref="TimeProvider.System"/> slots are pooled; see <see cref="TimeoutSlot"/>. With any
/// other provider <see cref="Rent"/> creates a slot and <see cref="Return"/> disposes it.
/// <para>
/// Each thread parks one slot, so the common rent-then-return on one thread touches no shared
/// state. The most recently returned slot takes the thread's place, whichever pool it belongs to;
/// the one it displaces goes back to its own pool's shared array, or is disposed if that pool has
/// been disposed or its array is full. A slot of a pool that is never used again therefore stays
/// parked only until the thread's next return, and a parked slot of a disposed pool is disposed
/// when found. A slot returned on another thread, after an <c>await</c>, goes to the shared array,
/// whose scan starts at a per-thread index so threads do not all contend on its first entry.
/// </para>
/// </remarks>
internal sealed class TimeoutSlotPool : IDisposable
{
    [ThreadStatic]
    private static TimeoutSlot? t_slot;

    private readonly TimeProvider _timeProvider;
    private readonly bool _reusable;
    private readonly TimeoutSlot?[] _items;
    private volatile bool _disposed;

    internal TimeoutSlotPool(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
        _reusable = ReferenceEquals(timeProvider, TimeProvider.System);
        _items = _reusable ? new TimeoutSlot?[Environment.ProcessorCount * 2] : [];
    }

    internal TimeoutSlot Rent()
    {
        if (!_reusable)
        {
            return new TimeoutSlot(_timeProvider, this, reusable: false);
        }

        var slot = t_slot;
        if (slot is not null)
        {
            if (ReferenceEquals(slot.Owner, this))
            {
                t_slot = null;
                return slot;
            }

            if (slot.Owner._disposed)
            {
                t_slot = null;
                slot.Dispose();
            }
        }

        var items = _items;
        var start = Environment.CurrentManagedThreadId % items.Length;
        for (var n = 0; n < items.Length; n++)
        {
            var i = (start + n) % items.Length;
            slot = items[i];
            if (slot is not null && Interlocked.CompareExchange(ref items[i], null, slot) == slot)
            {
                return slot;
            }
        }

        return new TimeoutSlot(_timeProvider, this, reusable: true);
    }

    internal void Return(TimeoutSlot slot)
    {
        if (!slot.TryComplete() || !_reusable || _disposed || !slot.TryReset())
        {
            slot.Dispose();
            return;
        }

        var displaced = t_slot;
        t_slot = slot;
        displaced?.Owner.ReturnShared(displaced);
    }

    private void ReturnShared(TimeoutSlot slot)
    {
        if (_disposed)
        {
            slot.Dispose();
            return;
        }

        var items = _items;
        var start = Environment.CurrentManagedThreadId % items.Length;
        for (var n = 0; n < items.Length; n++)
        {
            var i = (start + n) % items.Length;
            if (Interlocked.CompareExchange(ref items[i], slot, null) is null)
            {
                // Dispose may have drained the array between the check above and this store.
                if (_disposed)
                {
                    Interlocked.Exchange(ref items[i], null)?.Dispose();
                }

                return;
            }
        }

        slot.Dispose();
    }

    /// <summary>
    /// Disposes the shared slots. A slot parked on a thread is out of reach here; it is disposed
    /// when that thread next rents from another pool or displaces it by returning one.
    /// </summary>
    public void Dispose()
    {
        _disposed = true;
        for (var i = 0; i < _items.Length; i++)
        {
            Interlocked.Exchange(ref _items[i], null)?.Dispose();
        }
    }
}
