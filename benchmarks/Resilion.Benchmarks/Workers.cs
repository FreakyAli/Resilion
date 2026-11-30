namespace Resilion.Benchmarks;

/// <summary>
/// A fixed set of threads that run one piece of work concurrently per <see cref="Run"/>, created
/// once in setup so a contention benchmark measures contention, not thread creation. The
/// thread pool is not used because it injects threads slowly past the core count, so 64
/// requested callers would not actually run as 64.
/// </summary>
internal sealed class Workers : IDisposable
{
    private readonly Thread[] _threads;
    private readonly Barrier _start;
    private readonly Barrier _end;
    private volatile Action? _work;
    private volatile bool _stop;

    internal Workers(int count)
    {
        _start = new Barrier(count + 1);
        _end = new Barrier(count + 1);
        _threads = new Thread[count];
        for (var i = 0; i < count; i++)
        {
            _threads[i] = new Thread(Loop) { IsBackground = true };
            _threads[i].Start();
        }
    }

    internal void Run(Action work)
    {
        _work = work;
        _start.SignalAndWait();
        _end.SignalAndWait();
    }

    private void Loop()
    {
        while (true)
        {
            _start.SignalAndWait();
            if (_stop)
            {
                return;
            }

            _work!();
            _end.SignalAndWait();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _start.SignalAndWait();
        foreach (var t in _threads)
        {
            t.Join();
        }

        _start.Dispose();
        _end.Dispose();
    }
}
