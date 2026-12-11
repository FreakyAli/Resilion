# Chaos engineering

Deliberately inject faults, results, latency and custom behaviour into a pipeline so you can find
out whether your resilience configuration actually works. Lives in the `Resilion.Chaos` package.

```text
dotnet add package Resilion.Chaos
```

Zero third-party dependencies — it references `Resilion` and nothing else.

## Read this first: the production guard

**The defaults inject.** `Enabled` is `true` and `InjectionRate` is `0.001`, so a chaos strategy
added to a pipeline starts injecting on roughly one call in a thousand the moment it is built.
That is the right default for a package you add on purpose, and the wrong thing to discover by
accident.

Gate it on the environment, every time:

```csharp
using Resilion;
using Resilion.Chaos;

var pipeline = Pipeline.Create(b => b
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddChaosFault(new ChaosFaultStrategyOptions
    {
        EnabledGenerator = _ => !env.IsProduction(),   // <- the guard
        InjectionRate = 0.05,
        FaultGenerator = _ => new HttpRequestException("chaos: simulated transport failure"),
    }));
```

`EnabledGenerator` is evaluated per call, so it also works with a feature flag that flips at
runtime.

## The four strategies

| Strategy | Injects | Use it to test |
|---|---|---|
| `AddChaosFault` | an exception | retry and circuit breaker exception predicates |
| `AddChaosOutcome` | a result *or* a failure | result-based predicates — a 503, an empty payload |
| `AddChaosLatency` | a delay | timeouts, and hedging that should overtake a slow call |
| `AddChaosBehavior` | anything you write | killing a dependency, filling a disk, dropping a connection |

`AddChaosOutcome` is typed-only — it has no `PipelineBuilder` overload. A `Strategy<TResult>` added
to a pipeline executing a different result type cannot run, so an untyped overload would be a trap
with no correct use. The other three are result-agnostic and work on both builders.

## Chaos goes innermost

**Add chaos last.** A chaos strategy placed outside a retry injects its fault before the retry can
see it, so the retry never observes a failure:

```csharp
// Wrong — the fault is thrown before Retry is reached, so Retry never sees it and the
// experiment passes while proving nothing.
Pipeline.Create(b => b
    .AddChaosFault(options)
    .AddRetry(retryOptions));

// Right — Retry wraps the chaos, sees the injected fault, and retries.
Pipeline.Create(b => b
    .AddRetry(retryOptions)
    .AddChaosFault(options));
```

Getting this wrong is worse than a normal misconfiguration because it fails *silently and
positively*: the run completes, nothing errors, and you conclude your resilience works.

Resilion emits an ordering **warning** when a chaos strategy is not innermost. It is a warning
rather than an error because stacking several chaos strategies at the end is legitimate, and a
deliberate mid-pipeline injection between an outer and an inner pipeline is conceivable.

## Testing chaos: the `Randomizer` seam

Injection is a coin flip, which would make every test statistical. `Randomizer` replaces the source
of randomness so it isn't:

```csharp
Randomizer = () => 0.0   // always inject, while enabled and the rate is above zero
Randomizer = () => 1.0   // never inject
```

The randomizer is **not consulted** when the strategy is disabled or the effective rate is zero.
Nothing is injected in either case, whatever the randomizer would return. Otherwise it is consulted
on **every** decision, with no short-circuit at a rate of `1.0`. So `() => 0.0` injects at any rate
above zero, and `() => 1.0` never injects. This is the supported way to test a chaos configuration, and it is the same idea
as `PipelineBuilder.TimeProvider` for time — without it, chaos strategies would be as untestable as
a strategy that reads `TimeProvider.System` directly.

`AddChaosLatency` takes `builder.TimeProvider`, so `FakeTimeProvider` drives injected delays:

```csharp
var time = new FakeTimeProvider();
var pipeline = Pipeline.Create(b =>
{
    b.TimeProvider = time;
    b.AddChaosLatency(1.0, TimeSpan.FromSeconds(30));
});

var task = pipeline.ExecuteAsync(ct => CallAsync(ct)).AsTask();
time.Advance(TimeSpan.FromSeconds(30));
await task;
```

## Shared options

Every chaos strategy inherits these:

| Option | Default | Meaning |
|---|---|---|
| `InjectionRate` | `0.001` | probability of injecting, `[0, 1]` |
| `InjectionRateGenerator` | `null` | per-call rate; **overrides** `InjectionRate` |
| `Enabled` | `true` | whether the strategy is active at all |
| `EnabledGenerator` | `null` | per-call check; **overrides** `Enabled` |
| `Randomizer` | `Random.Shared` | source of the injection decision |

**A generator always wins over its static counterpart**, uniformly across all four strategies — the
decision is made in one place so they cannot drift apart.

Out-of-range values are handled differently depending on when they are known. A bad static
`InjectionRate` **throws at `Add*` time**, where the stack trace points at your configuration. A
generator returning something out of range is **clamped**, because it runs mid-execution where an
exception would be indistinguishable from an injected fault.

## Prefer `FaultGenerator` over `Fault`

```csharp
// Preferred
FaultGenerator = _ => new HttpRequestException("chaos"),

// Works, but degrades
Fault = new HttpRequestException("chaos"),
```

`Outcome<T>.FromException` captures with `ExceptionDispatchInfo`, so rethrowing one shared instance
appends to its stack trace on every injection and the traces get progressively less readable.

A `FaultGenerator` returning `null` skips injection for that call, which lets a generator filter on
the context. The injection counter is not incremented in that case — it counts injections, not
decisions.

## Custom behaviour

```csharp
b.AddChaosBehavior(new ChaosBehaviorStrategyOptions
{
    EnabledGenerator = _ => !env.IsProduction(),
    InjectionRate = 0.01,
    Behavior = _ => { proxy.DropConnections(); return default; },
});
```

`Behavior` is a `ResilienceEventHandler<ChaosGeneratorArgs>` — a delegate returning `ValueTask`,
so a synchronous payload returns `default` and runs inline, and an `async` payload is awaited.

An exception from `Behavior` becomes the call's **failed outcome**, as an injected fault does. The
rest of the pipeline is skipped, and outer strategies see the failure: an outer retry retries it.
With nothing outside to handle it, the pipeline rethrows it to the caller. An exception from
`OnBehaviorInjected` is not treated as an injected fault. It propagates as a bug in the observer.

## Telemetry

Injections increment `resilion.chaos.injections` on the existing `Resilion` meter, so a single
`.AddMeter("Resilion")` picks them up alongside everything else.

| Tag | Value |
|---|---|
| `pipeline.name` | the pipeline's name |
| `operation.key` | the execution's operation key |
| `chaos.strategy` | `fault`, `outcome`, `latency` or `behavior` |

The tag key is available as `ResilionTelemetry.ChaosStrategyTag`. See
[telemetry.md](telemetry.md).

## Synchronous execution

All four strategies implement real synchronous paths. Injected latency on the sync path blocks
the calling thread, measured by the pipeline's `TimeProvider` exactly as the async path is — so a
`FakeTimeProvider` drives it. Since the calling thread is the one blocked, run the sync call on
another thread and advance the clock from the test.

## Chaos in the standard HTTP pipeline

`AddStandardResilienceHandler`'s pipeline is fixed, but its strategies are available as a building
block, so you can add chaos innermost without copying the defaults:

```csharp
services.AddHttpClient("api").AddResilienceHandler("api-chaos", b => b
    .AddStandardResilienceStrategies()
    .AddChaosOutcome(new ChaosOutcomeStrategyOptions<HttpResponseMessage>
    {
        InjectionRate = 0.1,
        EnabledGenerator = _ => !env.IsProduction(),
        OutcomeGenerator = _ => Outcome<HttpResponseMessage>.FromResult(
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
    }));
```

This answers "does my standard handler really retry a 503?" by making one happen. See
[http.md](http.md#extending-the-standard-pipeline) for how this path differs from the standard
handler (request replay is the handler's argument), and
[response disposal](http.md#response-disposal) for when discarded responses are disposed: when
attempts cannot overlap, as here, the previous response is disposed as soon as the next attempt
begins.

That disposal covers only responses the inner handler actually returned. **An injected response
never reaches the transport, so the handler does not track it**: when the retry discards an
injected 503, nothing disposes it. That is harmless for a bare `new HttpResponseMessage(...)`,
which holds no connection, but an `OutcomeGenerator` that hands out responses with content or other
resources owns their cleanup — dispose them from `OnRetry`, or keep them free of anything that
needs disposing.

## Injection rates from configuration

Turning injection up for a game day, or down during an incident, should not need a deploy. Each
strategy has a bindable DTO in `Resilion.Chaos.Configuration` — in the chaos package itself, so
`Resilion.Extensions` users who never run chaos do not pull it in. They follow the same pattern as
the [configuration DTOs](configuration.md): plain POCOs whose defaults match the options records,
projected with `ToOptions()`.

| Bindable DTO | Bindable values | Projects into |
|---|---|---|
| `ChaosFaultStrategyConfiguration` | `InjectionRate` | `ChaosFaultStrategyOptions` |
| `ChaosOutcomeStrategyConfiguration` | `InjectionRate` | `ChaosOutcomeStrategyOptions<TResult>` (via `ToOptions<TResult>()`) |
| `ChaosLatencyStrategyConfiguration` | `InjectionRate`, `Latency` | `ChaosLatencyStrategyOptions` |
| `ChaosBehaviorStrategyConfiguration` | `InjectionRate` | `ChaosBehaviorStrategyOptions` |

```json
{
  "Chaos": {
    "Fault":   { "InjectionRate": 0.05 },
    "Latency": { "InjectionRate": 0.1, "Latency": "00:00:02" }
  }
}
```

```csharp
services.Configure<ChaosFaultStrategyConfiguration>(config.GetSection("Chaos:Fault"));

// Configuration carries the rate; code carries the production guard and the payload.
services.AddResiliencePipeline<ChaosFaultStrategyConfiguration>("api", (b, chaos) => b
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddChaosFault(chaos.ToOptions() with
    {
        EnabledGenerator = _ => !env.IsProduction(),
        FaultGenerator = _ => new HttpRequestException("chaos: simulated transport failure"),
    }));
```

With `AddResiliencePipeline<TOptions>` the pipeline is rebuilt when the section changes, so the
rate is adjustable at runtime — see [dynamic-reload.md](dynamic-reload.md) for the rules that come
with reload.

Things to know:

- **There is no `Enabled` in configuration, on purpose.** The production guard is
  `EnabledGenerator`, a delegate, and stays in code. A bindable `Enabled = true` in a config file
  could switch chaos on in production. **An `"Enabled"` key in the section is silently ignored by
  the binder** — it does not turn chaos off. To stop injecting from configuration, set
  `"InjectionRate": 0`.
- **Fault, outcome and behaviour still need their payload in code.** An exception, an `Outcome<T>`
  and a callback cannot be bound, so `ToOptions()` alone throws at `Add*` time until you add
  `FaultGenerator`/`Fault`, `OutcomeGenerator`/`Outcome` or `Behavior` with `with`. Latency is the
  one projection that is complete on its own.
- **Values are validated where they always are** — by the options records at `Add*` time, so a rate
  of `1.5` fails at startup with the usual message.
- A `TimeSpan` written as a bare number binds as **days**; write `"00:00:02"`. See
  [configuration.md](configuration.md#binding-notes).

## See also

- [pipelines.md](pipelines.md) — strategy ordering in general
- [testing.md](testing.md) — `FakeTimeProvider` and telemetry capture
- [telemetry.md](telemetry.md) — the full instrument list
