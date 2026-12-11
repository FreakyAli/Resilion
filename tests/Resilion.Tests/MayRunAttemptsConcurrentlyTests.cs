using Resilion.RateLimiting;
using System.Threading.RateLimiting;
using Xunit;

namespace Resilion.Tests;

/// <summary>
/// <see cref="Pipeline.MayRunAttemptsConcurrently"/> (future-plans #73). A wrong <c>false</c> is
/// the dangerous answer — Resilion.Http would dispose a response another attempt still uses — so
/// every built-in strategy is pinned, and the unknowns must report <c>true</c>.
/// </summary>
public class MayRunAttemptsConcurrentlyTests
{
    private sealed class PassThrough : Strategy
    {
        protected internal override ValueTask<Outcome<TResult>> ExecuteAsync<TResult>(
            Func<ResilienceContext, ValueTask<Outcome<TResult>>> callback, ResilienceContext context)
            => callback(context);
    }

    [Fact]
    public void EmptyPipeline_IsSequential()
    {
        Assert.False(Pipeline.Empty.MayRunAttemptsConcurrently);
        Assert.False(Pipeline.Create<string>(_ => { }).MayRunAttemptsConcurrently);
    }

    [Fact]
    public void SequentialBuiltIns_AreSequential()
    {
        using var limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = 1, QueueLimit = 0 });
        var untyped = Pipeline.Create(b => b
            .AddRateLimiter(new RateLimiterStrategyOptions { RateLimiter = limiter })
            .AddTimeout(TimeSpan.FromSeconds(10))
            .AddRetry(new RetryStrategyOptions())
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions()));
        var typed = Pipeline.Create<string>(b => b
            .AddFallback(new FallbackStrategyOptions<string> { FallbackAction = "x" })
            .AddRetry(new RetryStrategyOptions<string>())
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<string>()));

        Assert.False(untyped.MayRunAttemptsConcurrently);
        Assert.False(typed.MayRunAttemptsConcurrently);
    }

    [Theory]
    [InlineData(0)]          // parallel
    [InlineData(100)]        // latency
    public void ParallelOrLatencyHedging_MayOverlap(int delayMs)
    {
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 3,
            HedgingDelay = TimeSpan.FromMilliseconds(delayMs),
        }));

        Assert.True(pipeline.MayRunAttemptsConcurrently);
    }

    [Fact]
    public void HedgingWithADelayGenerator_MayOverlap()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 3,
            HedgingDelay = Timeout.InfiniteTimeSpan,
            HedgingDelayGenerator = _ => Timeout.InfiniteTimeSpan,
        }));

        Assert.True(pipeline.MayRunAttemptsConcurrently);
    }

    [Fact]
    public void SequentialHedging_IsSequential()
    {
        var infinite = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 3,
            HedgingDelay = Timeout.InfiniteTimeSpan,
        }));
        var single = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 1,
            HedgingDelay = TimeSpan.Zero,
        }));

        Assert.False(infinite.MayRunAttemptsConcurrently);
        Assert.False(single.MayRunAttemptsConcurrently);
    }

    [Fact]
    public void CustomStrategies_AreAssumedToOverlap()
    {
        var subclass = Pipeline.Create(b => b.AddStrategy(new PassThrough()));
        var delegateBased = Pipeline.Create<string>(b => b.AddStrategy("pass", (ctx, next) => next(ctx)));

        Assert.True(subclass.MayRunAttemptsConcurrently);
        Assert.True(delegateBased.MayRunAttemptsConcurrently);
    }

    [Fact]
    public void ComposedPipelines_AreIncluded()
    {
        var hedged = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 2,
            HedgingDelay = TimeSpan.Zero,
        }));
        var sequential = Pipeline.Create<string>(b => b.AddRetry(new RetryStrategyOptions<string>()));

        var outerAroundHedged = Pipeline.Create<string>(b => b
            .AddTimeout(TimeSpan.FromSeconds(5))
            .AddPipeline(hedged));
        var outerAroundSequential = Pipeline.Create<string>(b => b
            .AddTimeout(TimeSpan.FromSeconds(5))
            .AddPipeline(sequential));

        Assert.True(outerAroundHedged.MayRunAttemptsConcurrently);
        Assert.False(outerAroundSequential.MayRunAttemptsConcurrently);
    }
}
