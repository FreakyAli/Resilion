using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Resilion.Tests;

public class HedgingStrategyTests
{
    // ──────────────────────────────────────────────────────────────────
    // Single attempt — no hedging
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task MaxHedgedAttempts1_NoHedging()
    {
        var callCount = 0;
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string> { MaxHedgedAttempts = 1 }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            Interlocked.Increment(ref callCount);
            return new ValueTask<string>("ok");
        });

        Assert.Equal("ok", result);
        Assert.Equal(1, callCount);
    }

    // ──────────────────────────────────────────────────────────────────
    // Primary succeeds — no hedging needed
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_PrimarySucceeds_ReturnsImmediately()
    {
        var callCount = 0;
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.FromSeconds(2),
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            Interlocked.Increment(ref callCount);
            return new ValueTask<string>("fast");
        });

        Assert.Equal("fast", result);
        // Primary succeeds immediately, hedged attempts may or may not launch
        // depending on timing, but the result should always be "fast".
    }

    // ──────────────────────────────────────────────────────────────────
    // Parallel mode (delay = 0) — all attempts launch simultaneously
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ParallelMode_AllAttemptsLaunch()
    {
        var callCount = 0;
        var barrier = new TaskCompletionSource<bool>();

        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.Zero, // Parallel mode
                ShouldHandle = outcome => outcome.Exception is not null,
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            var attempt = Interlocked.Increment(ref callCount);
            // All attempts return the same result immediately.
            return new ValueTask<string>($"attempt-{attempt}");
        });

        // At least one attempt should have completed.
        Assert.StartsWith("attempt-", result);
    }

    // ──────────────────────────────────────────────────────────────────
    // Sequential mode (InfiniteTimeSpan) — waits for failure before next
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SequentialMode_TriesOneAtATime()
    {
        var callCount = 0;

        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            var attempt = Interlocked.Increment(ref callCount);
            if (attempt < 3)
            {
                throw new InvalidOperationException($"fail-{attempt}");
            }

            return new ValueTask<string>("success");
        });

        Assert.Equal("success", result);
        Assert.Equal(3, callCount);
    }

    [Fact]
    public async Task SequentialMode_JudgesEachOutcomeOnce_AndReturnsTheLastFailure()
    {
        // Resilion.Http disposes a sequential attempt's response when the next one starts, so a
        // handled outcome must not be handed to ShouldHandle again after that.
        var callCount = 0;
        var judged = new List<string>();

        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
                ShouldHandle = outcome =>
                {
                    lock (judged)
                    {
                        judged.Add(outcome.GetResultOrDefault()!);
                    }

                    return true;
                },
            }));

        var result = await pipeline.ExecuteAsync(ct =>
            new ValueTask<string>($"fail-{Interlocked.Increment(ref callCount)}"));

        Assert.Equal("fail-3", result);
        Assert.Equal(["fail-1", "fail-2", "fail-3"], judged);
    }

    // ──────────────────────────────────────────────────────────────────
    // All attempts fail
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AllAttemptsFail_ThrowsLastException()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.Zero,
            }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.ExecuteAsync(ct =>
            {
                throw new InvalidOperationException("always fail");
                return new ValueTask<string>("unreachable");
            }).AsTask());

        Assert.Equal("always fail", ex.Message);
    }

    // ──────────────────────────────────────────────────────────────────
    // Custom ActionGenerator
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ActionGenerator_CustomActionsPerAttempt()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
                ActionGenerator = ctx => ctx.AttemptNumber switch
                {
                    0 => ct => throw new InvalidOperationException("primary fails"),
                    1 => ct => throw new InvalidOperationException("secondary fails"),
                    2 => ct => new ValueTask<string>("tertiary wins"),
                    _ => null,
                },
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            // This shouldn't be called because ActionGenerator provides all actions.
            throw new InvalidOperationException("should not reach");
            return new ValueTask<string>("unreachable");
        });

        Assert.Equal("tertiary wins", result);
    }

    // ──────────────────────────────────────────────────────────────────
    // OnHedging callback
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OnHedging_FiredForEachHedgedAttempt()
    {
        var hedgingEvents = new List<int>();
        ResilienceEventHandler<OnHedgingEvent<string>> onHedging = e =>
        {
            hedgingEvents.Add(e.AttemptNumber);
            return default;
        };

        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.Zero,
                OnHedging = onHedging,
            }));

        await pipeline.ExecuteAsync(ct => new ValueTask<string>("ok"));

        // OnHedging should have been called for attempts 1 and 2 (not 0, the primary).
        Assert.Contains(1, hedgingEvents);
        Assert.Contains(2, hedgingEvents);
    }

    [Fact]
    public async Task EachAttempt_SeesTheContextAsItWasWhenThatAttemptLaunched()
    {
        // The attempt context is copied when the attempt is launched, not whenever the thread pool
        // gets round to starting it — so OnHedging preparing attempt 1 cannot leak into attempt 0.
        var key = new ResiliencePropertyKey<int>("attempt");
        var seen = new System.Collections.Concurrent.ConcurrentBag<int>();
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.Zero,
                ShouldHandle = o => o.TryGetResult(out var r) && r == "fail",
                OnHedging = e => { e.Context.Properties.Set(key, e.AttemptNumber); return default; },
            }));

        for (var run = 0; run < 50; run++)
        {
            seen.Clear();
            var context = ResilienceContextPool.Shared.Rent();
            await pipeline.ExecuteOutcomeAsync(
                (_, ctx) =>
                {
                    seen.Add(ctx.Properties.TryGetValue(key, out var n) ? n : 0);
                    return new ValueTask<Outcome<string>>(Outcome<string>.FromResult("fail"));
                },
                0,
                context);
            ResilienceContextPool.Shared.Return(context);

            Assert.Equal([0, 1, 2], seen.Order());
        }
    }

    // ──────────────────────────────────────────────────────────────────
    // Sync execution — sequential fallback
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Sync_ExecutesSequentially()
    {
        var callCount = 0;

        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan, // Sequential mode
            }));

        var result = pipeline.Execute(ct =>
        {
            callCount++;
            if (callCount < 3)
            {
                throw new InvalidOperationException("fail");
            }

            return "success";
        });

        Assert.Equal("success", result);
        Assert.Equal(3, callCount);
    }

    [Fact]
    public void Sync_NonSequentialMode_Throws()
    {
        // Parallel and latency hedging modes require concurrent execution, which the sync path
        // can't provide — it must throw rather than silently degrade to sequential.
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.FromSeconds(1), // Latency mode
            }));

        Assert.Throws<InvalidOperationException>(() =>
            pipeline.Execute(ct => "unreachable"));
    }

    [Fact]
    public void Sync_ParallelMode_Throws()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.Zero, // Parallel mode
            }));

        Assert.Throws<InvalidOperationException>(() =>
            pipeline.Execute(ct => "unreachable"));
    }

    // ──────────────────────────────────────────────────────────────────
    // User cancellation
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UserCancellation_PropagatesOCE()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = TimeSpan.Zero,
            }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            pipeline.ExecuteAsync(ct =>
            {
                ct.ThrowIfCancellationRequested();
                return new ValueTask<string>("unreachable");
            }, cts.Token).AsTask());
    }

    // ──────────────────────────────────────────────────────────────────
    // Result-based hedging
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ResultBasedHedging_RetriesOnBadResult()
    {
        var callCount = 0;

        var pipeline = Pipeline.Create<int>(b => b.AddHedging(
            new HedgingStrategyOptions<int>
            {
                MaxHedgedAttempts = 3,
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
                ShouldHandle = outcome =>
                    outcome.TryGetResult(out var val) && val < 0,
            }));

        var result = await pipeline.ExecuteAsync(ct =>
        {
            var attempt = Interlocked.Increment(ref callCount);
            return new ValueTask<int>(attempt < 3 ? -1 : 42);
        });

        Assert.Equal(42, result);
    }

    // ──────────────────────────────────────────────────────────────────
    // Options validation
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public void ZeroMaxAttempts_ThrowsAtBuildTime()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Pipeline.Create<string>(b => b.AddHedging(
                new HedgingStrategyOptions<string> { MaxHedgedAttempts = 0 })));
    }

    [Fact]
    public void NegativeDelay_ThrowsAtBuildTime()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Pipeline.Create<string>(b => b.AddHedging(
                new HedgingStrategyOptions<string> { HedgingDelay = TimeSpan.FromSeconds(-1) })));
    }

    // ──────────────────────────────────────────────────────────────────
    // Properties propagation to hedged attempts
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Properties_PropagatedToHedgedAttempts()
    {
        var propertyKey = new ResiliencePropertyKey<string>("test-key");
        string? capturedValue = null;

        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 2,
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
            }));

        // Use ExecuteOutcomeAsync so we can set properties on the context.
        var context = ResilienceContextPool.Shared.Rent();
        context.Properties.Set(propertyKey, "propagated-value");

        try
        {
            var state = new HedgingPropertyTestState { CallCount = 0, OriginalContext = context, PropertyKey = propertyKey, CapturedValue = null };
            var outcome = await pipeline.ExecuteOutcomeAsync(
                static (state, ctx) =>
                {
                    var attempt = Interlocked.Increment(ref state.CallCount);
                    if (attempt == 1)
                    {
                        return new ValueTask<Outcome<string>>(
                            Outcome<string>.FromException(new InvalidOperationException("fail")));
                    }

                    // Second attempt — check if properties were propagated from the current attempt's context.
                    ctx.Properties.TryGetValue(state.PropertyKey, out var val);
                    state.CapturedValue = val;
                    return new ValueTask<Outcome<string>>(Outcome<string>.FromResult("ok"));
                },
                state,
                context);

            // The captured value should reflect what was set on the original context.
            // The hedging strategy creates a per-attempt context copy with properties copied from original.
            Assert.Equal("propagated-value", state.CapturedValue);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }
    }

    private class HedgingPropertyTestState
    {
        public int CallCount;
        public ResilienceContext OriginalContext = null!;
        public ResiliencePropertyKey<string> PropertyKey;
        public string? CapturedValue;
    }

    // ──────────────────────────────────────────────────────────────────
    // Latency mode (HedgingDelay > 0) — the core hedging use case
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LatencyMode_PrimarySlow_SecondaryFiresAfterDelayAndWins()
    {
        var fakeTime = new FakeTimeProvider();
        var callCount = 0;
        var primaryTcs = new TaskCompletionSource<string>();

        var pipeline = Pipeline.Create<string>(b =>
        {
            b.TimeProvider = fakeTime;
            b.AddHedging(new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 2,
                HedgingDelay = TimeSpan.FromSeconds(2),
            });
        });

        var executeTask = pipeline.ExecuteAsync(ct =>
        {
            var attempt = Interlocked.Increment(ref callCount);
            return attempt == 1
                ? new ValueTask<string>(primaryTcs.Task) // primary: never completes on its own
                : new ValueTask<string>("secondary-fast");
        }).AsTask();

        // Let the primary attempt actually start running on its own Task.Run thread
        // before we advance the clock past the hedging delay.
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        fakeTime.Advance(TimeSpan.FromSeconds(3));

        var result = await executeTask;

        Assert.Equal("secondary-fast", result);
        Assert.Equal(2, callCount);
    }

    [Fact]
    public async Task LatencyMode_PrimarySucceedsBeforeDelay_SecondaryNeverFires()
    {
        var fakeTime = new FakeTimeProvider();
        var callCount = 0;

        var pipeline = Pipeline.Create<string>(b =>
        {
            b.TimeProvider = fakeTime;
            b.AddHedging(new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 2,
                HedgingDelay = TimeSpan.FromSeconds(2),
            });
        });

        var result = await pipeline.ExecuteAsync(ct =>
        {
            Interlocked.Increment(ref callCount);
            return new ValueTask<string>("primary-fast");
        });

        Assert.Equal("primary-fast", result);

        // Even if we advance well past the hedging delay after the primary already completed,
        // no secondary attempt should have been launched.
        fakeTime.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, callCount);
    }

    [Fact]
    public async Task LatencyMode_BothSlow_SecondaryEventuallySucceeds()
    {
        var fakeTime = new FakeTimeProvider();
        var callCount = 0;
        var primaryTcs = new TaskCompletionSource<string>();
        var secondaryTcs = new TaskCompletionSource<string>();

        var pipeline = Pipeline.Create<string>(b =>
        {
            b.TimeProvider = fakeTime;
            b.AddHedging(new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 2,
                HedgingDelay = TimeSpan.FromSeconds(2),
            });
        });

        var executeTask = pipeline.ExecuteAsync(ct =>
        {
            var attempt = Interlocked.Increment(ref callCount);
            return attempt == 1
                ? new ValueTask<string>(primaryTcs.Task)
                : new ValueTask<string>(secondaryTcs.Task);
        }).AsTask();

        // Let the primary start, then advance past the hedging delay so the secondary launches.
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        fakeTime.Advance(TimeSpan.FromSeconds(3));
        await Task.Delay(TimeSpan.FromMilliseconds(50));

        // Both attempts are still pending — now let the secondary win.
        secondaryTcs.SetResult("secondary-wins");

        var result = await executeTask;
        Assert.Equal("secondary-wins", result);
    }

    // ──────────────────────────────────────────────────────────────────
    // Cleanup: non-cooperative losing attempt doesn't hang indefinitely
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Cleanup_NonCooperativeLosingAttempt_DoesNotHangIndefinitely()
    {
        var callCount = 0;

        var pipeline = Pipeline.Create<string>(b => b.AddHedging(
            new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 2,
                HedgingDelay = TimeSpan.Zero, // Parallel mode — both launch immediately.
            }));

        var sw = System.Diagnostics.Stopwatch.StartNew();

        var result = await pipeline.ExecuteAsync(ct =>
        {
            var attempt = Interlocked.Increment(ref callCount);
            if (attempt == 1)
            {
                // Winning attempt: succeeds immediately.
                return new ValueTask<string>("winner");
            }

            // Losing attempt: ignores cancellation entirely (never observes the token).
            // The strategy's cleanup path must bound how long it waits for this to finish.
            return new ValueTask<string>(Task.Run(() =>
            {
                Thread.Sleep(TimeSpan.FromMinutes(10));
                return "never";
            }));
        });

        sw.Stop();

        Assert.Equal("winner", result);
        // The strategy's cleanup deadline is a bounded few seconds, not indefinite.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15),
            $"Expected bounded cleanup, took {sw.Elapsed}.");
    }

    // ──────────────────────────────────────────────────────────────────
    // HedgingDelayGenerator — future-plans #12
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_HedgingDelayGenerator_OverridesStaticDelay()
    {
        var fakeTime = new FakeTimeProvider();
        var sends = 0;
        var pipeline = Pipeline.Create<string>(b =>
        {
            b.TimeProvider = fakeTime;
            b.AddHedging(new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 2,
                // Would be sequential; the generator makes it parallel instead.
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
                HedgingDelayGenerator = _ => TimeSpan.Zero,
            });
        });

        await pipeline.ExecuteAsync(ct =>
        {
            Interlocked.Increment(ref sends);
            return new ValueTask<string>("ok");
        });

        Assert.Equal(2, sends);
    }

    [Fact]
    public async Task Async_HedgingDelayGenerator_ReceivesAttemptNumberOfTheAttemptBeingLaunched()
    {
        var observed = new List<int>();
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 3,
            HedgingDelayGenerator = args =>
            {
                lock (observed) { observed.Add(args.AttemptNumber); }
                return TimeSpan.Zero;
            },
        }));

        await pipeline.ExecuteAsync(ct => new ValueTask<string>("ok"));

        // 0 is the primary, which is never "launched as a hedge", so the first hedge is 1.
        Assert.Equal([1, 2], observed);
    }

    [Fact]
    public async Task Async_HedgingDelayGenerator_ReceivesExecutionContext()
    {
        ResilienceContext? seen = null;
        var pipeline = Pipeline.Create<string>(b =>
        {
            b.Name = "generator-context";
            b.AddHedging(new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 2,
                HedgingDelayGenerator = args => { seen = args.Context; return TimeSpan.Zero; },
            });
        });

        await pipeline.ExecuteAsync(ct => new ValueTask<string>("ok"));

        Assert.NotNull(seen);
    }

    [Fact]
    public async Task Async_HedgingDelayGenerator_PerAttemptModeSelection()
    {
        // Attempt 1 parallel, attempt 2 sequential: the generator picks the mode per attempt.
        var fakeTime = new FakeTimeProvider();
        var sends = 0;
        var pipeline = Pipeline.Create<string>(b =>
        {
            b.TimeProvider = fakeTime;
            b.AddHedging(new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 3,
                HedgingDelayGenerator = args => args.AttemptNumber == 1
                    ? TimeSpan.Zero
                    : System.Threading.Timeout.InfiniteTimeSpan,
            });
        });

        var result = await pipeline.ExecuteAsync(ct =>
        {
            Interlocked.Increment(ref sends);
            return new ValueTask<string>("ok");
        });

        Assert.Equal("ok", result);
        // Two launched immediately; the third waits on its predecessor, which succeeds, so the
        // loop returns without launching it.
        Assert.Equal(2, sends);
    }

    [Fact]
    public async Task Async_HedgingDelayGenerator_NegativeValue_ClampedToZero()
    {
        var sends = 0;
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 2,
            HedgingDelayGenerator = _ => TimeSpan.FromSeconds(-5),
        }));

        await pipeline.ExecuteAsync(ct =>
        {
            Interlocked.Increment(ref sends);
            return new ValueTask<string>("ok");
        });

        // Clamped to zero, so it behaves as parallel rather than throwing.
        Assert.Equal(2, sends);
    }

    [Fact]
    public void Sync_HedgingDelayGeneratorSet_Throws()
    {
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 2,
            HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
            HedgingDelayGenerator = _ => TimeSpan.Zero,
        }));

        var ex = Assert.Throws<InvalidOperationException>(() => pipeline.Execute(ct => "ok"));

        Assert.Contains("HedgingDelayGenerator", ex.Message);
    }

    [Fact]
    public void Options_HedgingDelayGeneratorSet_SkipsStaticDelayValidation()
    {
        // A negative static delay is normally rejected, but is ignored when a generator is set.
        var pipeline = Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
        {
            MaxHedgedAttempts = 2,
            HedgingDelay = TimeSpan.FromSeconds(-1),
            HedgingDelayGenerator = _ => TimeSpan.Zero,
        }));

        Assert.NotNull(pipeline);
    }

    [Fact]
    public void Options_NegativeStaticDelayWithoutGenerator_StillThrows()
        => Assert.Throws<ArgumentOutOfRangeException>(() =>
            Pipeline.Create<string>(b => b.AddHedging(new HedgingStrategyOptions<string>
            {
                MaxHedgedAttempts = 2,
                HedgingDelay = TimeSpan.FromSeconds(-1),
            })));
}
