# Testing

How to test code that uses Resilion.

## Replace with empty pipeline

Simplest approach — bypass resilience for unit tests:

```csharp
// Production
var pipeline = Pipeline.Create(b => b.AddRetry().AddTimeout(TimeSpan.FromSeconds(10)));

// Test
var pipeline = Pipeline.Empty;  // No strategies, direct passthrough
```

## TimeProvider for deterministic tests

All time-dependent strategies (Timeout, Retry delays, Circuit Breaker recovery) accept `TimeProvider` through the builder. Use `FakeTimeProvider` from `Microsoft.Extensions.TimeProvider.Testing`:

```xml
<PackageReference Include="Microsoft.Extensions.TimeProvider.Testing" Version="9.0.0" />
```

```csharp
using Microsoft.Extensions.Time.Testing;

[Fact]
public async Task Timeout_Fires_After_Configured_Duration()
{
    var fakeTime = new FakeTimeProvider();

    var pipeline = Pipeline.Create(b =>
    {
        b.TimeProvider = fakeTime;
        b.AddTimeout(TimeSpan.FromSeconds(5));
    });

    var task = pipeline.ExecuteAsync(async ct =>
    {
        await Task.Delay(TimeSpan.FromMinutes(1), fakeTime, ct);
        return "late";
    });

    fakeTime.Advance(TimeSpan.FromSeconds(6));

    await Assert.ThrowsAsync<TimeoutRejectedException>(() => task.AsTask());
}
```

### The synchronous path too

`Execute()` delays — retry backoff, injected chaos latency — use the same `TimeProvider`. The
difference is that the calling thread is the one blocked, so it cannot advance the clock itself:
run the call on another thread and advance from the test. Advance in a loop, because the first
`Advance` can land before the blocked thread has created its timer.

```csharp
[Fact]
public void Sync_Retry_Waits_On_The_Fake_Clock()
{
    var time = new FakeTimeProvider();
    var calls = 0;
    var pipeline = Pipeline.Create(b =>
    {
        b.TimeProvider = time;
        b.AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 1,
            Delay = RetryDelay.Constant(TimeSpan.FromHours(1)),
            UseJitter = false,
        });
    });

    using var firstAttempt = new ManualResetEventSlim();
    Exception? failure = null;
    var thread = new Thread(() =>
    {
        try
        {
            pipeline.Execute(_ =>
            {
                if (++calls == 1)
                {
                    firstAttempt.Set();
                    throw new InvalidOperationException();
                }
                return "ok";
            });
        }
        catch (Exception ex)
        {
            failure = ex;                           // an unhandled exception here would crash the test host
        }
    })
    { IsBackground = true };                        // never keeps the test host alive
    thread.Start();

    Assert.True(firstAttempt.Wait(TimeSpan.FromSeconds(10)), "The first attempt never ran.");
    Assert.False(thread.Join(200));                 // past the first attempt, and an hour of fake time has not passed
    var deadline = DateTime.UtcNow.AddSeconds(10);  // bounded, in case the wait ignores the fake clock
    while (!thread.Join(10) && DateTime.UtcNow < deadline) time.Advance(TimeSpan.FromHours(1));
    Assert.False(thread.IsAlive, "The retry did not wait on the fake clock.");
    Assert.Null(failure);
    Assert.Equal(2, calls);
}
```

## Testing retry behavior

```csharp
[Fact]
public async Task Retries_Three_Times_Then_Succeeds()
{
    var callCount = 0;
    var pipeline = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
    {
        MaxRetryAttempts = 3,
        Delay = RetryDelay.None,  // No delays in tests
    }));

    var result = await pipeline.ExecuteAsync(ct =>
    {
        callCount++;
        if (callCount < 3)
            throw new InvalidOperationException("transient");
        return new ValueTask<string>("recovered");
    });

    Assert.Equal("recovered", result);
    Assert.Equal(3, callCount);
}
```

## Testing circuit breaker state

Assert on the state directly with `CircuitBreakerStateProvider`:

```csharp
[Fact]
public async Task Circuit_Opens_After_Failures()
{
    var state = new CircuitBreakerStateProvider();
    var pipeline = Pipeline.Create(b => b.AddCircuitBreaker(new CircuitBreakerStrategyOptions
    {
        FailureRatioThreshold = 0.5,
        MinimumThroughput = 2,
        StateProvider = state,
    }));

    Assert.Equal(CircuitState.Closed, state.State);

    for (var i = 0; i < 2; i++)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await pipeline.ExecuteAsync<string>(ct => throw new InvalidOperationException()));
    }

    Assert.Equal(CircuitState.Open, state.State);
}
```

This is an observation-only convenience for *inspecting* state. Production code must not branch on it — see
[circuit-breaker.md](circuit-breaker.md#do-not-gate-execution-on-it).

Alternatively, trip the circuit and verify rejection, which also exercises the caller's path:

```csharp
[Fact]
public async Task Circuit_Trips_After_Failures()
{
    var pipeline = Pipeline.Create(b => b.AddCircuitBreaker(new CircuitBreakerStrategyOptions
    {
        FailureRatioThreshold = 0.5,
        MinimumThroughput = 4,
        BreakDuration = TimeSpan.FromSeconds(30),
    }));

    // 4 failures = 100% failure rate, above 50% threshold
    for (var i = 0; i < 4; i++)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.ExecuteAsync<int>(ct =>
                throw new InvalidOperationException("fail")).AsTask());
    }

    // Next call rejected
    await Assert.ThrowsAsync<CircuitBrokenException>(() =>
        pipeline.ExecuteAsync(ct => new ValueTask<int>(1)).AsTask());
}
```

## Testing with manual circuit control

```csharp
[Fact]
public async Task Manual_Isolation_Rejects_All()
{
    var control = new CircuitBreakerManualControl();
    var pipeline = Pipeline.Create(b => b.AddCircuitBreaker(new CircuitBreakerStrategyOptions
    {
        ManualControl = control,
    }));

    await control.IsolateAsync();

    await Assert.ThrowsAsync<CircuitBrokenException>(() =>
        pipeline.ExecuteAsync(ct => new ValueTask<int>(1)).AsTask());
}
```

## Testing fallback

```csharp
[Fact]
public async Task Fallback_Returns_Default_On_Failure()
{
    var pipeline = Pipeline.Create<string>(b => b.AddFallback(
        new FallbackStrategyOptions<string> { FallbackAction = "default" }));

    var result = await pipeline.ExecuteAsync(ct =>
    {
        throw new Exception("fail");
        return new ValueTask<string>("unreachable");
    });

    Assert.Equal("default", result);
}
```

## Testing callbacks

Capture event args to verify strategy behavior:

```csharp
[Fact]
public async Task OnRetry_Receives_Correct_Attempt_Numbers()
{
    var attempts = new List<int>();
    var pipeline = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
    {
        MaxRetryAttempts = 3,
        Delay = RetryDelay.None,
        OnRetry = e => { attempts.Add(e.AttemptNumber); return default; },
    }));

    await Assert.ThrowsAsync<Exception>(() =>
        pipeline.ExecuteAsync<int>(ct => throw new Exception("fail")).AsTask());

    Assert.Equal([1, 2, 3], attempts);
}
```

## Tips

- Use `RetryDelay.None` in tests to avoid real delays
- Use `FakeTimeProvider` for timeout/circuit breaker recovery testing
- Use `Pipeline.Empty` when resilience behavior is not under test
- Use callbacks (`OnRetry`, `OnTimeout`, etc.) to verify strategy activation without inspecting internals
