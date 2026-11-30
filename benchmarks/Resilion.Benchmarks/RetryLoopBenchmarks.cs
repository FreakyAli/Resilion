using BenchmarkDotNet.Attributes;

namespace Resilion.Benchmarks;

/// <summary>
/// All four retry loops — untyped and typed, async and sync — on the happy path and on a path that
/// actually retries twice before succeeding. Exists to pin the cost of the shared retry loop
/// (future-plans #27): the four used to be independent copies, and merging them must not regress
/// any of them.
/// </summary>
/// <remarks>
/// Delays are <see cref="RetryDelay.None"/> so the measurement is the loop, not a timer. The
/// untyped retry path has to throw to retry — it can only handle exceptions — so its retrying
/// numbers are dominated by exception cost; compare them before/after, not against the typed ones.
/// </remarks>
[MemoryDiagnoser]
public class RetryLoopBenchmarks
{
    private Pipeline _untyped = null!;
    private Pipeline<string> _typed = null!;

    private sealed class Counter
    {
        public int Calls;
    }

    [GlobalSetup]
    public void Setup()
    {
        _untyped = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 3,
            Delay = RetryDelay.None,
            UseJitter = false,
        }));

        _typed = Pipeline.Create<string>(b => b.AddRetry(new RetryStrategyOptions<string>
        {
            MaxRetryAttempts = 3,
            Delay = RetryDelay.None,
            UseJitter = false,
            ShouldHandle = o => !o.IsSuccess || o.Result == "retry",
        }));
    }

    // ── Happy path ───────────────────────────────────────────────

    [Benchmark(Baseline = true)]
    public ValueTask<string> Untyped_Async_HappyPath()
        => _untyped.ExecuteAsync(static (_, _) => new ValueTask<string>("ok"), (object?)null);

    [Benchmark]
    public string Untyped_Sync_HappyPath()
        => _untyped.Execute(static (_, _) => "ok", (object?)null);

    [Benchmark]
    public ValueTask<string> Typed_Async_HappyPath()
        => _typed.ExecuteAsync(static (_, _) => new ValueTask<string>("ok"), (object?)null);

    [Benchmark]
    public string Typed_Sync_HappyPath()
        => _typed.Execute(static (_, _) => "ok", (object?)null);

    // ── Two retries, then success ────────────────────────────────

    [Benchmark]
    public ValueTask<string> Untyped_Async_TwoRetries()
        => _untyped.ExecuteAsync(
            static (c, _) => ++c.Calls % 3 == 0
                ? new ValueTask<string>("ok")
                : throw new InvalidOperationException(),
            new Counter());

    [Benchmark]
    public string Untyped_Sync_TwoRetries()
        => _untyped.Execute(
            static (c, _) => ++c.Calls % 3 == 0 ? "ok" : throw new InvalidOperationException(),
            new Counter());

    [Benchmark]
    public ValueTask<string> Typed_Async_TwoRetries()
        => _typed.ExecuteAsync(
            static (c, _) => new ValueTask<string>(++c.Calls % 3 == 0 ? "ok" : "retry"),
            new Counter());

    [Benchmark]
    public string Typed_Sync_TwoRetries()
        => _typed.Execute(static (c, _) => ++c.Calls % 3 == 0 ? "ok" : "retry", new Counter());
}
