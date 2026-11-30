using Xunit;

namespace Resilion.Tests;

/// <summary>
/// The synchronous <c>ExecuteOutcome</c> overloads: the outcome comes back without being thrown,
/// and the behaviour matches <c>ExecuteOutcomeAsync</c> for the same pipeline.
/// </summary>
public class ExecuteOutcomeSyncTests
{
    private static Pipeline RetryingPipeline(string? name = null) => Pipeline.Create(b =>
    {
        b.Name = name;
        b.AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 2, Delay = RetryDelay.None });
    });

    private static Pipeline<string> RetryingTypedPipeline(string? name = null) => Pipeline.Create<string>(b =>
    {
        b.Name = name;
        b.AddRetry(new RetryStrategyOptions<string>
        {
            MaxRetryAttempts = 2,
            Delay = RetryDelay.None,
            ShouldHandle = o => o.Exception is not null || (o.TryGetResult(out var r) && r == "retry"),
        });
    });

    // ─── Untyped ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Untyped_Success_ReturnsSuccessOutcome()
    {
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var outcome = Pipeline.Empty.ExecuteOutcome(
                static (state, _) => Outcome<string>.FromResult(state + "!"),
                "ok",
                context);

            Assert.True(outcome.IsSuccess);
            Assert.Equal("ok!", outcome.Result);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    [Fact]
    public void Untyped_FailedOutcome_IsReturnedNotThrown_AfterRetries()
    {
        var attempts = 0;
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var outcome = RetryingPipeline().ExecuteOutcome(
                (_, _) =>
                {
                    attempts++;
                    return Outcome<int>.FromException(new InvalidOperationException("boom"));
                },
                0,
                context);

            Assert.True(outcome.IsFailure);
            Assert.Equal("boom", Assert.IsType<InvalidOperationException>(outcome.Exception).Message);
            Assert.Equal(3, attempts);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    [Fact]
    public void Untyped_RetriesToSuccess()
    {
        var attempts = 0;
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var outcome = RetryingPipeline().ExecuteOutcome(
                (_, _) => ++attempts < 3
                    ? Outcome<int>.FromException(new InvalidOperationException())
                    : Outcome<int>.FromResult(attempts),
                0,
                context);

            Assert.True(outcome.IsSuccess);
            Assert.Equal(3, outcome.Result);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    [Fact]
    public void Untyped_NullArguments_Throw()
    {
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            Assert.Throws<ArgumentNullException>(() =>
                Pipeline.Empty.ExecuteOutcome<int, int>(null!, 0, context));
            Assert.Throws<ArgumentNullException>(() =>
                Pipeline.Empty.ExecuteOutcome(static (_, _) => Outcome<int>.FromResult(1), 0, null!));
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    // ─── Typed ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Typed_HandledResult_IsRetried_AndTheLastOutcomeReturned()
    {
        var attempts = 0;
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var outcome = RetryingTypedPipeline().ExecuteOutcome(
                (_, _) =>
                {
                    attempts++;
                    return Outcome<string>.FromResult("retry");
                },
                0,
                context);

            Assert.True(outcome.IsSuccess);
            Assert.Equal("retry", outcome.Result);
            Assert.Equal(3, attempts);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    [Fact]
    public void Typed_FailedOutcome_IsReturnedNotThrown()
    {
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var outcome = RetryingTypedPipeline().ExecuteOutcome(
                static (_, _) => Outcome<string>.FromException(new TimeoutException("slow")),
                0,
                context);

            Assert.True(outcome.IsFailure);
            Assert.IsType<TimeoutException>(outcome.Exception);
            Assert.Throws<TimeoutException>(() => outcome.ThrowIfFailed());
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    [Fact]
    public void Typed_NullArguments_Throw()
    {
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            Assert.Throws<ArgumentNullException>(() =>
                Pipeline<string>.Empty.ExecuteOutcome<int>(null!, 0, context));
            Assert.Throws<ArgumentNullException>(() =>
                Pipeline<string>.Empty.ExecuteOutcome(static (_, _) => Outcome<string>.FromResult("x"), 0, null!));
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    // ─── Parity with ExecuteOutcomeAsync ────────────────────────────────────────────────────

    [Theory]
    [InlineData(1)] // succeeds first time
    [InlineData(2)] // succeeds on the second attempt
    [InlineData(9)] // never succeeds: retries exhausted on a handled result
    public async Task Typed_MatchesAsync_ForTheSamePipeline(int succeedOnAttempt)
    {
        var pipeline = RetryingTypedPipeline("parity");

        var syncAttempts = 0;
        var syncContext = ResilienceContextPool.Shared.Rent();
        Outcome<string> sync;
        try
        {
            sync = pipeline.ExecuteOutcome(
                (target, _) => ++syncAttempts >= target
                    ? Outcome<string>.FromResult("ok")
                    : Outcome<string>.FromResult("retry"),
                succeedOnAttempt,
                syncContext);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(syncContext);
        }

        var asyncAttempts = 0;
        var asyncContext = ResilienceContextPool.Shared.Rent();
        Outcome<string> async;
        try
        {
            async = await pipeline.ExecuteOutcomeAsync(
                (target, _) => new ValueTask<Outcome<string>>(++asyncAttempts >= target
                    ? Outcome<string>.FromResult("ok")
                    : Outcome<string>.FromResult("retry")),
                succeedOnAttempt,
                asyncContext);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(asyncContext);
        }

        Assert.Equal(async, sync);
        Assert.Equal(asyncAttempts, syncAttempts);
    }

    [Fact]
    public async Task Untyped_MatchesAsync_OnExhaustedFailure()
    {
        var pipeline = RetryingPipeline("parity");
        var error = new InvalidOperationException("same");

        var syncAttempts = 0;
        var syncContext = ResilienceContextPool.Shared.Rent();
        Outcome<int> sync;
        try
        {
            sync = pipeline.ExecuteOutcome(
                (e, _) => { syncAttempts++; return Outcome<int>.FromException(e); },
                error,
                syncContext);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(syncContext);
        }

        var asyncAttempts = 0;
        var asyncContext = ResilienceContextPool.Shared.Rent();
        Outcome<int> async;
        try
        {
            async = await pipeline.ExecuteOutcomeAsync(
                (e, _) => { asyncAttempts++; return new ValueTask<Outcome<int>>(Outcome<int>.FromException(e)); },
                error,
                asyncContext);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(asyncContext);
        }

        Assert.Same(async.Exception, sync.Exception);
        Assert.Equal(asyncAttempts, syncAttempts);
    }

    [Fact]
    public void ThrowingCallback_Propagates_LikeTheAsyncPath()
    {
        // The action reports failure through the outcome. An exception thrown instead is not
        // captured, on either path — this pins that the sync overload did not quietly diverge.
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            Assert.Throws<FormatException>(() => Pipeline.Empty.ExecuteOutcome<int, int>(
                static (_, _) => throw new FormatException(),
                0,
                context));

            Assert.Throws<FormatException>(() => Pipeline.Empty.ExecuteOutcomeAsync<int, int>(
                static (_, _) => throw new FormatException(),
                0,
                context));
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    // ─── Context handling ───────────────────────────────────────────────────────────────────

    [Fact]
    public void PipelineName_IsStamped_AndTheExecutionIsMarkedSynchronous()
    {
        string? seenName = null;
        var seenSynchronous = false;
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            RetryingTypedPipeline("orders").ExecuteOutcome(
                (_, ctx) =>
                {
                    seenName = ctx.PipelineName;
                    seenSynchronous = ctx.IsSynchronous;
                    return Outcome<string>.FromResult("ok");
                },
                0,
                context);

            Assert.Equal("orders", seenName);
            Assert.True(seenSynchronous);

            // Restored: the caller owns this context and may hand it to ExecuteOutcomeAsync next.
            Assert.False(context.IsSynchronous);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    [Fact]
    public void CallerOwnedContext_IsNotReturnedByThePipeline_AndIsReusableAfterTheCallerReturnsIt()
    {
        var pool = new ResilienceContextPool(maxPoolSize: 1);
        var context = pool.Rent();
        context.OperationKey = "op";
        context.Properties.Set(new ResiliencePropertyKey<string>("k"), "v");

        var outcome = RetryingPipeline("p").ExecuteOutcome(
            static (_, _) => Outcome<int>.FromException(new InvalidOperationException()),
            0,
            context);
        Assert.True(outcome.IsFailure);

        // Exactly as ExecuteOutcomeAsync: the pipeline never returns a caller-owned context, so
        // the pool is still empty and renting creates a fresh instance.
        var other = pool.Rent();
        Assert.NotSame(context, other);

        pool.Return(context);
        var reused = pool.Rent();

        Assert.Same(context, reused);
        Assert.Null(reused.OperationKey);
        Assert.Null(reused.PipelineName);
        Assert.False(reused.IsSynchronous);
        Assert.False(reused.Properties.TryGetValue(new ResiliencePropertyKey<string>("k"), out _));
    }
}
