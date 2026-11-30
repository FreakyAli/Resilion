using BenchmarkDotNet.Attributes;

namespace Resilion.Benchmarks;

/// <summary>
/// The circuit breaker's Closed-state lock — the library's only lock taken on every call — under
/// 1–64 concurrent callers, end to end through a pipeline. future-plans #54 condition (b), and
/// contention coverage the suite lacked regardless: every other benchmark is single-threaded.
/// </summary>
/// <remarks>
/// Failures are <em>results</em> on a typed pipeline, not exceptions. The existing
/// <c>CircuitBreakerLoadBenchmarks</c> throws on 20% of calls, which costs ~7 µs per throw and
/// buries the lock entirely; here the lock is a measurable share of each call.
/// </remarks>
[MemoryDiagnoser]
public class CircuitBreakerContentionBenchmarks
{
    private const int TotalOps = 64_000;

    [Params(1, 4, 16, 64)]
    public int Concurrency;

    private Workers _workers = null!;
    private Pipeline<string> _pipeline = null!;
    private Action _work = null!;

    [GlobalSetup]
    public void Setup()
    {
        _pipeline = Pipeline.Create<string>(b => b.AddCircuitBreaker(new CircuitBreakerStrategyOptions<string>
        {
            // ~12.5% result failures, never enough to trip.
            FailureRatioThreshold = 0.8,
            MinimumThroughput = 1000,
            SamplingDuration = TimeSpan.FromSeconds(60),
            ShouldHandle = o => o.TryGetResult(out var r) && r == "fail",
        }));

        _workers = new Workers(Concurrency);
        var perThread = TotalOps / Concurrency;
        _work = () =>
        {
            for (var i = 0; i < perThread; i++)
            {
                var fail = (i & 7) == 0;
                _pipeline.Execute(static (f, _) => f ? "fail" : "ok", fail);
            }
        };
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _workers.Dispose();
        _pipeline.Dispose();
    }

    [Benchmark(OperationsPerInvoke = TotalOps)]
    public void Closed_MixedTraffic_Concurrent() => _workers.Run(_work);
}
