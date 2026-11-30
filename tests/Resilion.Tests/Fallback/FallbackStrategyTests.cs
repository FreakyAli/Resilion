using Resilion.Tests.TestSupport;
using Xunit;

namespace Resilion.Tests;

public class FallbackStrategyTests
{
    // ──────────────────────────────────────────────────────────────────
    // Happy path — no fallback triggered
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_Success_NoFallback()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = "default",
            }));

        var result = await pipeline.ExecuteAsync(ct => new ValueTask<string>("ok"));
        Assert.Equal("ok", result);
    }

    [Fact]
    public void Sync_Success_NoFallback()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = "default",
            }));

        var result = pipeline.Execute(ct => "ok");
        Assert.Equal("ok", result);
    }

    // ──────────────────────────────────────────────────────────────────
    // Constant value fallback
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_ConstantFallback_ReturnedOnException()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = "fallback-value",
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            throw new InvalidOperationException("fail");
            return new ValueTask<string>("unreachable");
        });

        Assert.Equal("fallback-value", result);
    }

    [Fact]
    public void Sync_ConstantFallback_ReturnedOnException()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = "fallback-value",
            }));

        var result = pipeline.Execute(ct =>
        {
            throw new InvalidOperationException("fail");
            return "unreachable";
        });

        Assert.Equal("fallback-value", result);
    }

    // ──────────────────────────────────────────────────────────────────
    // Sync factory fallback
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_SyncFactory_ComputesFallback()
    {
        Func<FallbackContext<string>, string> factory =
            ctx => $"fallback-for-{ctx.Exception?.GetType().Name}";

        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = factory,
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            throw new TimeoutException("timed out");
            return new ValueTask<string>("unreachable");
        });

        Assert.Equal("fallback-for-TimeoutException", result);
    }

    // ──────────────────────────────────────────────────────────────────
    // Async factory fallback
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_AsyncFactory_ComputesFallback()
    {
        Func<FallbackContext<string>, ValueTask<string>> factory =
            async ctx =>
            {
                await Task.Yield();
                return "async-fallback";
            };

        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = factory,
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            throw new InvalidOperationException("fail");
            return new ValueTask<string>("unreachable");
        });

        Assert.Equal("async-fallback", result);
    }

    // ──────────────────────────────────────────────────────────────────
    // Result-based fallback
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_FallbackOnBadResult()
    {
        var pipeline = Pipeline.Create<int>(b => b.AddFallback(
            new FallbackStrategyOptions<int>
            {
                FallbackAction = 0,
                ShouldHandle = outcome =>
                    outcome.TryGetResult(out var val) && val < 0,
            }));

        var result = await pipeline.ExecuteAsync(ct => new ValueTask<int>(-1));
        Assert.Equal(0, result);

        result = await pipeline.ExecuteAsync(ct => new ValueTask<int>(42));
        Assert.Equal(42, result);
    }

    // ──────────────────────────────────────────────────────────────────
    // OperationCanceledException — not handled by default
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_OCE_NotHandledByDefault()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = "fallback",
            }));

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            pipeline.ExecuteAsync(ct =>
            {
                throw new OperationCanceledException();
                return new ValueTask<string>("unreachable");
            }).AsTask());
    }

    // ──────────────────────────────────────────────────────────────────
    // OnFallback callback
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_OnFallback_IsFired()
    {
        OnFallbackEvent<string>? capturedEvent = null;
        ResilienceEventHandler<OnFallbackEvent<string>> onFallback = e =>
        {
            capturedEvent = e;
            return default;
        };

        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = "replacement",
                OnFallback = onFallback,
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            throw new InvalidOperationException("fail");
            return new ValueTask<string>("unreachable");
        });

        Assert.Equal("replacement", result);
        Assert.NotNull(capturedEvent);
        Assert.Equal("replacement", capturedEvent.Value.FallbackResult);
        Assert.IsType<InvalidOperationException>(capturedEvent.Value.Outcome.Exception);
    }

    // ──────────────────────────────────────────────────────────────────
    // Composition — Fallback wrapping Retry
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task FallbackWrappingRetry_FallbackCatchesExhaustedRetries()
    {
        var callCount = 0;

        var pipeline = Pipeline.Create<string>(b => b
            .AddFallback(new FallbackStrategyOptions<string>
            {
                FallbackAction = "exhausted-fallback",
            })
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = 2,
                Delay = RetryDelay.None,
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            callCount++;
            throw new InvalidOperationException("always fail");
            return new ValueTask<string>("unreachable");
        });

        Assert.Equal("exhausted-fallback", result);
        Assert.Equal(3, callCount);
    }

    // ──────────────────────────────────────────────────────────────────
    // Options validation
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public void MissingFallbackAction_ThrowsAtBuildTime()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Pipeline.Create<string>(b => b.AddFallback(
                new FallbackStrategyOptions<string>())));
    }

    // ──────────────────────────────────────────────────────────────────
    // Fallback factory that throws — exception propagates
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_FallbackFactoryThrows_ExceptionPropagates()
    {
        Func<FallbackContext<string>, string> factory =
            _ => throw new NotImplementedException("factory broke");

        var pipeline = Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string>
            {
                FallbackAction = factory,
            }));

        await Assert.ThrowsAsync<NotImplementedException>(() =>
            pipeline.ExecuteAsync(ct =>
            {
                throw new InvalidOperationException("trigger");
                return new ValueTask<string>("unreachable");
            }).AsTask());
    }

    // ──────────────────────────────────────────────────────────────────
    // Async factory on the synchronous path (future-plans #70)
    // ──────────────────────────────────────────────────────────────────

    private static Pipeline<string> FailingThenFallback(Func<FallbackContext<string>, ValueTask<string>> factory)
        => Pipeline.Create<string>(b => b.AddFallback(
            new FallbackStrategyOptions<string> { FallbackAction = factory }));

    private static string ExecuteFailing(Pipeline<string> pipeline)
        => pipeline.Execute(ct =>
        {
            throw new InvalidOperationException("fail");
            return "unreachable";
        });

    [Fact]
    public void Sync_AsyncFactoryCompletingSynchronously_RunsOnTheCallingThread()
    {
        // The factory used to be pushed onto the thread pool unconditionally.
        var ranOn = 0;
        var pipeline = FailingThenFallback(_ =>
        {
            ranOn = Environment.CurrentManagedThreadId;
            return new ValueTask<string>("fallback");
        });

        var result = ExecuteFailing(pipeline);

        Assert.Equal("fallback", result);
        Assert.Equal(Environment.CurrentManagedThreadId, ranOn);
    }

    [Fact]
    public void Sync_AsyncFactoryUnderSynchronizationContext_DoesNotDeadlockOrHop()
    {
        var context = new DeadEndSynchronizationContext();
        var startedOn = 0;
        var pipeline = FailingThenFallback(async _ =>
        {
            startedOn = Environment.CurrentManagedThreadId;
            await Task.Yield();
            return "fallback";
        });

        var invokedOn = 0;
        var (completed, result, error) = SyncContextTestSupport.RunOnContext(
            context,
            () =>
            {
                invokedOn = Environment.CurrentManagedThreadId;
                return ExecuteFailing(pipeline);
            },
            TimeSpan.FromSeconds(10));

        Assert.True(completed, "An async fallback factory deadlocked under a SynchronizationContext.");
        Assert.Null(error);
        Assert.Equal("fallback", result);
        Assert.Equal(invokedOn, startedOn);
        Assert.Equal(0, context.Posts);
    }

    [Fact]
    public void Sync_AsyncFactory_RestoresTheAmbientSynchronizationContext()
    {
        var context = new DeadEndSynchronizationContext();
        var pipeline = FailingThenFallback(async _ =>
        {
            await Task.Yield();
            return "fallback";
        });

        var (completed, same, error) = SyncContextTestSupport.RunOnContext(
            context,
            () =>
            {
                ExecuteFailing(pipeline);
                return ReferenceEquals(SynchronizationContext.Current, context);
            },
            TimeSpan.FromSeconds(10));

        Assert.True(completed);
        Assert.Null(error);
        Assert.True(same, "The sync fallback path must restore the caller's SynchronizationContext.");
    }

    [Fact]
    public async Task Sync_AsyncFactoryUnderNonDefaultTaskScheduler_DoesNotDeadlock()
    {
        // No SynchronizationContext, so clearing one cannot help: the factory's await captures
        // TaskScheduler.Current, whose only slot is held by the task blocked on the fallback.
        var exclusive = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;
        var pipeline = FailingThenFallback(async _ =>
        {
            await Task.Yield();
            return "fallback";
        });

        var run = Task.Factory.StartNew(
            () => ExecuteFailing(pipeline),
            CancellationToken.None,
            TaskCreationOptions.None,
            exclusive);

        var finished = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(run, finished);
        Assert.Equal("fallback", await run);
    }

    [Fact]
    public void Sync_AsyncFactoryThrowsAfterSuspending_PropagatesTheOriginalException()
    {
        var pipeline = FailingThenFallback(async _ =>
        {
            await Task.Yield();
            throw new NotImplementedException("factory broke");
        });

        var ex = Assert.Throws<NotImplementedException>(() => ExecuteFailing(pipeline));
        Assert.Equal("factory broke", ex.Message);
    }

    // ──────────────────────────────────────────────────────────────────
    // Bare lambdas via From / FromAsync (future-plans #72)
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task From_BareLambda_ComputesFallbackFromTheFailure()
    {
        // `FallbackAction = ctx => ...` is CS1660; this is the form that compiles.
        var pipeline = Pipeline.Create<string>(b => b.AddFallback(new FallbackStrategyOptions<string>
        {
            FallbackAction = FallbackAction<string>.From(ctx => $"fallback: {ctx.Exception?.Message}"),
        }));

        var result = await pipeline.ExecuteAsync(_ =>
            throw new InvalidOperationException("boom"));

        Assert.Equal("fallback: boom", result);
    }

    [Fact]
    public async Task FromAsync_BareAsyncLambda_ComputesFallback()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddFallback(new FallbackStrategyOptions<string>
        {
            FallbackAction = FallbackAction<string>.FromAsync(async ctx =>
            {
                await Task.Yield();
                return $"async fallback: {ctx.Exception?.Message}";
            }),
        }));

        var result = await pipeline.ExecuteAsync(_ =>
            throw new InvalidOperationException("boom"));

        Assert.Equal("async fallback: boom", result);
    }

    [Fact]
    public void From_And_FromAsync_WorkOnTheSyncPath()
    {
        var sync = Pipeline.Create<string>(b => b.AddFallback(new FallbackStrategyOptions<string>
        {
            FallbackAction = FallbackAction<string>.From(_ => "sync"),
        }));
        var async = Pipeline.Create<string>(b => b.AddFallback(new FallbackStrategyOptions<string>
        {
            FallbackAction = FallbackAction<string>.FromAsync(_ => new ValueTask<string>("async")),
        }));

        Assert.Equal("sync", sync.Execute(_ => throw new InvalidOperationException()));
        Assert.Equal("async", async.Execute(_ => throw new InvalidOperationException()));
    }

    [Fact]
    public void From_NullFactory_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => FallbackAction<string>.From(null!));
        Assert.Throws<ArgumentNullException>(() => FallbackAction<string>.FromAsync(null!));
    }

    [Fact]
    public void From_ProducesAConfiguredAction()
    {
        Assert.True(FallbackAction<int>.From(_ => 1).HasValue);
        Assert.True(FallbackAction<int>.FromAsync(_ => new ValueTask<int>(1)).HasValue);
    }
}
