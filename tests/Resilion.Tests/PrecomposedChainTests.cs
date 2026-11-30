using Xunit;

namespace Resilion.Tests;

/// <summary>
/// The pre-composed chain (future-plans #4): components no longer allocate a closure per call,
/// and the terminal travels in the context instead. These pin the saving and, mostly, the edge
/// cases where reading the terminal from the context could reach the wrong callback.
/// </summary>
public class PrecomposedChainTests
{
    private static RetryStrategyOptions<string> RetryOn(string value, int attempts)
        => new()
        {
            MaxRetryAttempts = attempts,
            Delay = RetryDelay.None,
            ShouldHandle = o => o.TryGetResult(out var r) && r == value,
        };

    [Fact]
    public async Task Retries_ReinvokeTheSameTerminal_AsyncAndSync()
    {
        var pipeline = Pipeline.Create<string>(b => b
            .AddTimeout(TimeSpan.FromSeconds(10))
            .AddRetry(RetryOn("retry", 3))
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<string> { MinimumThroughput = 1000 }));

        var asyncCalls = 0;
        var asyncResult = await pipeline.ExecuteAsync(_ => new ValueTask<string>(++asyncCalls < 3 ? "retry" : "ok"));
        var syncCalls = 0;
        var syncResult = pipeline.Execute(_ => ++syncCalls < 3 ? "retry" : "ok");

        Assert.Equal(("ok", 3), (asyncResult, asyncCalls));
        Assert.Equal(("ok", 3), (syncResult, syncCalls));
    }

    [Fact]
    public async Task NestedPipeline_RetriesOnBothSides_ReachTheRightContinuation()
    {
        // outer retry (1) → inner pipeline [retry (2)] → outer timeout → callback.
        // Every attempt must run the whole remainder: (1 + 1) × (2 + 1) = 6 calls.
        var inner = Pipeline.Create<string>(b => b.AddRetry(RetryOn("fail", 2)));
        var outer = Pipeline.Create<string>(b => b
            .AddRetry(RetryOn("fail", 1))
            .AddPipeline(inner)
            .AddTimeout(TimeSpan.FromSeconds(10)));

        var calls = 0;
        var result = await outer.ExecuteAsync(_ => { calls++; return new ValueTask<string>("fail"); });

        Assert.Equal("fail", result);
        Assert.Equal(6, calls);

        // And the inner pipeline still works standalone, sharing those components.
        var standaloneCalls = 0;
        await inner.ExecuteAsync(_ => { standaloneCalls++; return new ValueTask<string>("fail"); });
        Assert.Equal(3, standaloneCalls);
    }

    private sealed class ContextSwappingStrategy : Strategy<string>
    {
        protected internal override async ValueTask<Outcome<string>> ExecuteAsync(
            Func<ResilienceContext, ValueTask<Outcome<string>>> callback,
            ResilienceContext context)
        {
            // A custom strategy is free to call "next" with a context of its own.
            var mine = ResilienceContextPool.Shared.Rent(context.CancellationToken);
            try
            {
                return await callback(mine);
            }
            finally
            {
                ResilienceContextPool.Shared.Return(mine);
            }
        }
    }

    [Fact]
    public async Task CustomStrategy_PassingItsOwnContext_StillReachesTheCallback()
    {
        var pipeline = Pipeline.Create<string>(b => b
            .AddStrategy(new ContextSwappingStrategy())
            .AddRetry(RetryOn("retry", 2)));

        var calls = 0;
        var result = await pipeline.ExecuteAsync(_ => new ValueTask<string>(++calls < 3 ? "retry" : "ok"));

        Assert.Equal(("ok", 3), (result, calls));
    }

    [Fact]
    public async Task CallbackExecutingAnotherPipelineOnTheSameContext_DoesNotHijackTheOuterRetry()
    {
        var innerPipeline = Pipeline.Create<string>(b => b.AddRetry(RetryOn("inner-fail", 1)));
        var outerPipeline = Pipeline.Create<string>(b => b.AddRetry(RetryOn("outer-fail", 2)));

        var outerCalls = 0;
        var innerCalls = 0;
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var outcome = await outerPipeline.ExecuteOutcomeAsync(
                async (_, ctx) =>
                {
                    outerCalls++;
                    // Nested execution on the SAME context, mid-way through the outer one.
                    await innerPipeline.ExecuteOutcomeAsync(
                        (_, _) => { innerCalls++; return new ValueTask<Outcome<string>>(Outcome<string>.FromResult("inner-fail")); },
                        0,
                        ctx);
                    return Outcome<string>.FromResult(outerCalls < 3 ? "outer-fail" : "ok");
                },
                0,
                context);

            Assert.Equal("ok", outcome.Result);
            Assert.Equal(3, outerCalls);        // outer retried twice, reaching the OUTER callback
            Assert.Equal(6, innerCalls);        // inner retried once per outer attempt
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    [Fact]
    public async Task CallerOwnedContext_CanBeReusedAcrossExecutions()
    {
        var first = Pipeline.Create<string>(b => b.AddRetry(RetryOn("a-fail", 1)));
        var second = Pipeline.Create<string>(b => b.AddRetry(RetryOn("b-fail", 1)));
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var a = await first.ExecuteOutcomeAsync(
                (_, _) => new ValueTask<Outcome<string>>(Outcome<string>.FromResult("a")), 0, context);
            var b = second.ExecuteOutcome((_, _) => Outcome<string>.FromResult("b"), 0, context);
            var c = await second.ExecuteOutcomeAsync(
                async (_, _) => { await Task.Yield(); return Outcome<string>.FromResult("c"); }, 0, context);
            var d = await first.ExecuteOutcomeAsync(
                (_, _) => new ValueTask<Outcome<string>>(Outcome<string>.FromResult("d")), 0, context);

            Assert.Equal(["a", "b", "c", "d"], new[] { a.Result, b.Result, c.Result, d.Result });
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    [Fact]
    public async Task UntypedPipeline_AlternatingResultTypes_EachReachesItsOwnCallback()
    {
        var pipeline = Pipeline.Create(b => b
            .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 1, Delay = RetryDelay.None })
            .AddTimeout(TimeSpan.FromSeconds(10)));

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(i, await pipeline.ExecuteAsync(_ => new ValueTask<int>(i)));
            Assert.Equal($"s{i}", await pipeline.ExecuteAsync(_ => new ValueTask<string>($"s{i}")));
            Assert.Equal(i * 2L, pipeline.Execute(_ => i * 2L));
        }
    }

    [Fact]
    public async Task ParallelHedging_WithRetryInside_EveryAttemptReachesTheCallback()
    {
        var pipeline = Pipeline.Create<string>(b => b
            .AddHedging(new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.Zero,
                ShouldHandle = o => o.TryGetResult(out var r) && r == "fail",
            })
            .AddRetry(RetryOn("fail", 1)));

        var calls = 0;
        var result = await pipeline.ExecuteAsync(_ =>
        {
            Interlocked.Increment(ref calls);
            return new ValueTask<string>("fail");
        });

        Assert.Equal("fail", result);
        Assert.Equal(6, Volatile.Read(ref calls));   // 3 hedged attempts × (1 + 1 retry)
    }
}

/// <summary>
/// Runs alone. Allocation is measured per thread, but a tracing listener attached by a test running
/// in parallel (ActivityTests attaches one) makes every strategy start a real span — ~120 B each —
/// which would be measured here as if the chain allocated it.
/// </summary>
[CollectionDefinition(nameof(AllocationSensitive), DisableParallelization = true)]
public sealed class AllocationSensitive;

[Collection(nameof(AllocationSensitive))]
public class PrecomposedChainAllocationTests
{
    private static RetryStrategyOptions<string> RetryOn(string value, int attempts)
        => new()
        {
            MaxRetryAttempts = attempts,
            Delay = RetryDelay.None,
            ShouldHandle = o => o.TryGetResult(out var r) && r == value,
        };

    private static long BytesPerCall(Pipeline<string> pipeline)
    {
        for (var i = 0; i < 100; i++)
        {
            pipeline.Execute(static _ => "ok");   // warm up, and build the cached delegates
        }

        const int Calls = 1_000;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < Calls; i++)
        {
            pipeline.Execute(static _ => "ok");
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before) / Calls;
    }

    [Fact]
    public void AddingBuiltInStrategies_AddsNoPerCallAllocation()
    {
        // Before #4 each additional strategy cost a closure and a delegate (~96 B) per call.
        var one = Pipeline.Create<string>(b => b.AddRetry(RetryOn("never", 1)));
        var four = Pipeline.Create<string>(b => b
            .AddRetry(RetryOn("never", 1))
            .AddRetry(RetryOn("never", 1))
            .AddRetry(RetryOn("never", 1))
            .AddRetry(RetryOn("never", 1)));

        Assert.Equal(BytesPerCall(one), BytesPerCall(four));
    }
}
