using Xunit;

namespace Resilion.Tests;

/// <summary>
/// <c>DelayGenerator</c> — a retry delay that can depend on the outcome (future-plans #63).
/// Delays here are real but tiny; <c>OnRetry</c> reports the delay that was actually chosen.
/// </summary>
public class RetryDelayGeneratorTests
{
    private static readonly TimeSpan Generated = TimeSpan.FromMilliseconds(20);

    // A configured Delay that would be impossible to miss if it were used instead.
    private static readonly RetryDelay HugeDelay = RetryDelay.Exponential(TimeSpan.FromMinutes(10));

    // ── Typed: sees the full outcome ─────────────────────────────

    [Fact]
    public async Task Typed_Async_GeneratedDelayIsUsedUnjittered_AndSeesTheOutcome()
    {
        var seen = new List<(int Attempt, string? Result)>();
        var delays = new List<TimeSpan>();
        var calls = 0;

        var pipeline = Pipeline.Create<string>(b => b.AddRetry(new RetryStrategyOptions<string>
        {
            MaxRetryAttempts = 2,
            Delay = HugeDelay,
            UseJitter = true,
            ShouldHandle = o => o.TryGetResult(out var r) && r.StartsWith("retry", StringComparison.Ordinal),
            DelayGenerator = a =>
            {
                seen.Add((a.AttemptNumber, a.Outcome.GetResultOrDefault()));
                return Generated;
            },
            OnRetry = e => { delays.Add(e.RetryDelay); return default; },
        }));

        var result = await pipeline.ExecuteAsync(_ =>
            new ValueTask<string>(++calls < 3 ? $"retry-{calls}" : "ok"));

        Assert.Equal("ok", result);
        Assert.Equal([(1, "retry-1"), (2, "retry-2")], seen);
        Assert.Equal([Generated, Generated], delays);
    }

    [Fact]
    public void Typed_Sync_GeneratedDelayIsUsed()
    {
        var delays = new List<TimeSpan>();
        var calls = 0;

        var pipeline = Pipeline.Create<string>(b => b.AddRetry(new RetryStrategyOptions<string>
        {
            MaxRetryAttempts = 1,
            Delay = HugeDelay,
            ShouldHandle = o => o.TryGetResult(out var r) && r == "retry",
            DelayGenerator = _ => Generated,
            OnRetry = e => { delays.Add(e.RetryDelay); return default; },
        }));

        var result = pipeline.Execute(_ => ++calls == 1 ? "retry" : "ok");

        Assert.Equal("ok", result);
        Assert.Equal([Generated], delays);
    }

    // ── Untyped: sees the exception ──────────────────────────────

    [Fact]
    public async Task Untyped_Async_GeneratedDelayIsUsed_AndSeesTheException()
    {
        var thrown = new InvalidOperationException("transient");
        Exception? seen = null;
        var delays = new List<TimeSpan>();
        var calls = 0;

        var pipeline = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 1,
            Delay = HugeDelay,
            DelayGenerator = a => { seen = a.Exception; return Generated; },
            OnRetry = e => { delays.Add(e.RetryDelay); return default; },
        }));

        var result = await pipeline.ExecuteAsync(_ =>
            ++calls == 1 ? throw thrown : new ValueTask<string>("ok"));

        Assert.Equal("ok", result);
        Assert.Same(thrown, seen);
        Assert.Equal([Generated], delays);
    }

    [Fact]
    public void Untyped_Sync_GeneratedDelayIsUsed()
    {
        var delays = new List<TimeSpan>();
        var calls = 0;

        var pipeline = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 1,
            Delay = HugeDelay,
            DelayGenerator = _ => Generated,
            OnRetry = e => { delays.Add(e.RetryDelay); return default; },
        }));

        var result = pipeline.Execute(_ => ++calls == 1 ? throw new InvalidOperationException() : "ok");

        Assert.Equal("ok", result);
        Assert.Equal([Generated], delays);
    }

    // ── Fallback, caps and edge values ───────────────────────────

    [Fact]
    public async Task NullFromGenerator_FallsBackToDelay()
    {
        var configured = TimeSpan.FromMilliseconds(15);
        var delays = new List<TimeSpan>();
        var calls = 0;

        var pipeline = Pipeline.Create<string>(b => b.AddRetry(new RetryStrategyOptions<string>
        {
            MaxRetryAttempts = 1,
            Delay = RetryDelay.Constant(configured),
            UseJitter = false,
            ShouldHandle = o => o.TryGetResult(out var r) && r == "retry",
            DelayGenerator = _ => null,
            OnRetry = e => { delays.Add(e.RetryDelay); return default; },
        }));

        await pipeline.ExecuteAsync(_ => new ValueTask<string>(++calls == 1 ? "retry" : "ok"));

        Assert.Equal([configured], delays);
    }

    [Fact]
    public async Task MaxDelay_CapsAGeneratedDelay()
    {
        var cap = TimeSpan.FromMilliseconds(10);
        var delays = new List<TimeSpan>();
        var calls = 0;

        var pipeline = Pipeline.Create<string>(b => b.AddRetry(new RetryStrategyOptions<string>
        {
            MaxRetryAttempts = 1,
            MaxDelay = cap,
            ShouldHandle = o => o.TryGetResult(out var r) && r == "retry",
            DelayGenerator = _ => TimeSpan.FromHours(1),
            OnRetry = e => { delays.Add(e.RetryDelay); return default; },
        }));

        await pipeline.ExecuteAsync(_ => new ValueTask<string>(++calls == 1 ? "retry" : "ok"));

        Assert.Equal([cap], delays);
    }

    [Fact]
    public async Task NegativeGeneratedDelay_IsTreatedAsZero()
    {
        var delays = new List<TimeSpan>();
        var calls = 0;

        var pipeline = Pipeline.Create<string>(b => b.AddRetry(new RetryStrategyOptions<string>
        {
            MaxRetryAttempts = 1,
            Delay = HugeDelay,
            ShouldHandle = o => o.TryGetResult(out var r) && r == "retry",
            DelayGenerator = _ => TimeSpan.FromSeconds(-5),
            OnRetry = e => { delays.Add(e.RetryDelay); return default; },
        }));

        await pipeline.ExecuteAsync(_ => new ValueTask<string>(++calls == 1 ? "retry" : "ok"));

        Assert.Equal([TimeSpan.Zero], delays);
    }

    [Fact]
    public async Task GeneratorThrows_ExceptionPropagates()
    {
        var pipeline = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 1,
            DelayGenerator = _ => throw new FormatException("bad header"),
        }));

        var ex = await Assert.ThrowsAsync<FormatException>(() => pipeline.ExecuteAsync<string>(
            _ => throw new InvalidOperationException()).AsTask());
        Assert.Equal("bad header", ex.Message);
    }

    [Fact]
    public async Task NotCalledWhenNoRetryHappens()
    {
        var called = false;
        var pipeline = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
        {
            DelayGenerator = _ => { called = true; return TimeSpan.Zero; },
        }));

        await pipeline.ExecuteAsync(_ => new ValueTask<string>("ok"));

        Assert.False(called);
    }
}
