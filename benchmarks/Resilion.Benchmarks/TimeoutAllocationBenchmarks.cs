using BenchmarkDotNet.Attributes;

namespace Resilion.Benchmarks;

/// <summary>
/// future-plans #5: what a timeout costs per execution, and how much of that is the
/// <see cref="CancellationTokenSource"/> + <see cref="ITimer"/> pair that pooling could save.
/// </summary>
/// <remarks>
/// Decision rule, fixed before measuring: implement pooling only if the pair is &gt; 25% of a
/// timeout-only pipeline's bytes/op, AND a prototype removes &gt;= 20% of bytes/op with no
/// wall-clock regression. The second half is only worth building if the first holds.
/// </remarks>
[MemoryDiagnoser]
public class TimeoutAllocationBenchmarks
{
    private Pipeline _empty = null!;
    private Pipeline _timeout = null!;
    private Pipeline _timeoutFires = null!;

    [GlobalSetup]
    public void Setup()
    {
        _empty = Pipeline.Empty;
        _timeout = Pipeline.Create(b => b.AddTimeout(TimeSpan.FromSeconds(30)));
        _timeoutFires = Pipeline.Create(b => b.AddTimeout(TimeSpan.FromMilliseconds(1)));
    }

    [Benchmark(Baseline = true)]
    public ValueTask<string> EmptyPipeline()
        => _empty.ExecuteAsync(static (_, _) => new ValueTask<string>("ok"), (object?)null);

    /// <summary>The common case: the timeout never fires. TryReset would succeed every time.</summary>
    [Benchmark]
    public ValueTask<string> Timeout_HappyPath()
        => _timeout.ExecuteAsync(static (_, _) => new ValueTask<string>("ok"), (object?)null);

    /// <summary>The happy path on the synchronous <c>Execute</c> path.</summary>
    [Benchmark]
    public string Timeout_HappyPath_Sync()
        => _timeout.Execute(static (_, _) => "ok", (object?)null);

    private const int ParallelOperations = 4096;

    /// <summary>
    /// The happy path from every core at once: the case where a shared pool of timeouts could
    /// cost more than it saves.
    /// </summary>
    [Benchmark(OperationsPerInvoke = ParallelOperations)]
    public void Timeout_HappyPath_Parallel()
        => Parallel.For(0, ParallelOperations, _ => _timeout.Execute(static (_, _) => "ok", (object?)null));

    /// <summary>The timeout fires, so the CTS is cancelled and TryReset could not recycle it.</summary>
    [Benchmark]
    public async ValueTask<bool> Timeout_Fires()
    {
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var outcome = await _timeoutFires.ExecuteOutcomeAsync<string, object?>(
                static async (_, ctx) =>
                {
                    try
                    {
                        await Task.Delay(Timeout.Infinite, ctx.CancellationToken).ConfigureAwait(false);
                        return Outcome<string>.FromResult("unreachable");
                    }
                    catch (OperationCanceledException ex)
                    {
                        return Outcome<string>.FromException(ex);
                    }
                },
                null,
                context);
            return outcome.IsSuccess;
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    /// <summary>
    /// The pair alone, created and disposed exactly as TimeoutStrategy does on the happy path —
    /// the numerator of the "&gt; 25% of bytes" test.
    /// </summary>
    [Benchmark]
    public void CtsAndTimer_Only()
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
        var timer = TimeProvider.System.CreateTimer(
            static s => ((CancellationTokenSource)s!).Cancel(),
            cts,
            TimeSpan.FromSeconds(30),
            Timeout.InfiniteTimeSpan);
        timer.Dispose();
        cts.Dispose();
    }
}
