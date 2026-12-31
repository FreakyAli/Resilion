# Resilion

**A modern resilience library for .NET.** Retry, circuit breaker, timeout, fallback, rate limiting, hedging, and pipeline composition — with zero external dependencies in the core package.

[![CI](https://github.com/FreakyAli/Resilion/actions/workflows/ci.yml/badge.svg)](https://github.com/FreakyAli/Resilion/actions/workflows/ci.yml)
[![Tests](https://github.com/FreakyAli/Resilion/actions/workflows/test.yml/badge.svg)](https://github.com/FreakyAli/Resilion/actions/workflows/test.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)
[![NuGet](https://img.shields.io/nuget/v/Resilion.svg)](https://www.nuget.org/packages/Resilion)

> **Free forever.** Resilion has no paid tier, no "enterprise edition," and no plans to add one. If it's useful to you, consider [buying us a coffee](https://www.buymeacoffee.com/FreakyAli) — never a requirement, always appreciated.
>
> [![Buy Me A Coffee](https://img.shields.io/badge/Buy%20Me%20A%20Coffee-support-FFDD00?logo=buymeacoffee&logoColor=black)](https://www.buymeacoffee.com/FreakyAli)

## Quick Start

```csharp
using Resilion;

// Create a resilience pipeline with multiple strategies
var pipeline = Pipeline.Create(b => b
    .AddTimeout(TimeSpan.FromSeconds(30))
    .AddRetry(new RetryStrategyOptions
    {
        MaxRetryAttempts = 3,
        Delay = RetryDelay.Exponential(TimeSpan.FromSeconds(1)),
    })
    .AddCircuitBreaker(new CircuitBreakerStrategyOptions
    {
        FailureRatioThreshold = 0.5,
        MinimumThroughput = 10,
    })
    .AddTimeout(TimeSpan.FromSeconds(5)));

// Execute with the pipeline
var result = await pipeline.ExecuteAsync(
    static (httpClient, ct) => httpClient.GetStringAsync("https://api.example.com/data", ct),
    new HttpClient());
```

## Why Resilion?

Resilion is designed for .NET developers who want powerful resilience patterns without complexity:

> Coming from Polly? See [docs/migration-from-polly.md](docs/migration-from-polly.md) for a concept map and before/after code samples for the five most common patterns, or [docs/comparison-with-polly.md](docs/comparison-with-polly.md) for an honest side-by-side on where each library is stronger today.

### Zero Dependencies in Core
The `Resilion` package has **zero external dependencies**. Everything you need for production resilience is built-in.

### Simple, Fluent API
One `Pipeline.Create()` call. Chain strategies. Build. That's it. No framework to learn, no builder patterns, no magic.

```csharp
var pipeline = Pipeline.Create(b => b
    .AddRetry(options)
    .AddCircuitBreaker(options)
    .AddTimeout(duration));
```

### Sync and Async
Every built-in strategy has a **real synchronous implementation** on its own execution path —
a cancellation-aware blocking wait, not `.GetAwaiter().GetResult()` over the async path. This matters
on WinForms/WPF UI threads, ASP.NET Framework, and anywhere blocking on an async call risks
deadlock.

Three limits, so you can tell whether this covers your case:

- An **async** fallback factory or event handler (`OnRetry`, `OnTimeout`, …) is still async work
  run from a sync call, so the sync path has to block on it — sync-over-async. It does **not** hop
  threads to do so: the `SynchronizationContext` is cleared for the duration of the call, so the
  callback starts on the calling thread and only its continuations go to the pool. One that
  completes synchronously therefore costs nothing extra. The exception is a non-default
  `TaskScheduler`, where clearing the context cannot prevent the deadlock; there the callback runs
  on the thread pool.
- **Sync hedging is sequential-only.** Parallel and latency modes need real concurrency, so
  `Execute` throws for them rather than silently degrading.
  The same rule makes `AddStandardHedgingHandler` refuse `HttpClient.Send` unless hedging is
  sequential, and a custom HTTP pipeline containing parallel or latency hedging throw from it; the
  standard handler, and custom pipelines whose strategies all run synchronously, support `Send`
  fully.

Sync delays — retry backoff, injected chaos latency — are measured by the pipeline's
`TimeProvider` exactly as async ones are, so `FakeTimeProvider` drives sync tests too.
- A **custom** strategy must override `Execute`; the base implementation throws under a
  `SynchronizationContext` rather than risking a deadlock on your behalf. To call a user's event
  handler from your `Execute`, use the public `InvokeSync` extension — the same deadlock-safe
  helper the built-in strategies use ([docs/custom-strategies.md](docs/custom-strategies.md#invoking-a-users-callback)).

```csharp
// Synchronous execution
var result = pipeline.Execute(state => DoWork(state), httpClient);

// Asynchronous execution
var result = await pipeline.ExecuteAsync(async (state, ct) => 
    await DoWorkAsync(state, ct), httpClient);
```

### Outcome-Based Resilience
A predicate is just `Func<Outcome<T>, bool>` — a plain lambda is always sufficient.
`PredicateBuilder<T>` exists if you prefer composing clauses, but nothing requires it:

```csharp
var pipeline = Pipeline.Create<HttpResponseMessage>(b => b.AddRetry(
    new RetryStrategyOptions<HttpResponseMessage>
    {
        MaxRetryAttempts = 3,
        ShouldHandle = outcome =>
            outcome.Exception is HttpRequestException  // Handle exceptions
            || (outcome.TryGetResult(out var r) && (int)r.StatusCode >= 500),  // or result-based
    }));
```

### Simple Callbacks
Assign a lambda, a method group, or an async handler — one property takes all three:

```csharp
new RetryStrategyOptions
{
    // Synchronous: return default. Allocates nothing — a completed ValueTask is a struct.
    OnRetry = e => { logger.LogWarning("Retry attempt {Attempt}", e.AttemptNumber); return default; },
};

new RetryStrategyOptions { OnRetry = LogRetry };                       // method group
new RetryStrategyOptions { OnRetry = async e => await Track(e) };      // async
```

A synchronous handler runs inline on the calling thread, with no thread hop even when a
`SynchronizationContext` is installed.

### Composable Pipelines
Combine pre-built pipelines into larger ones:

```csharp
var basePipeline = Pipeline.Create(b => b
    .AddRetry(retryOptions)
    .AddCircuitBreaker(cbOptions));

var fullPipeline = Pipeline.Create(b => b
    .AddRateLimiter(rlOptions)
    .AddPipeline(basePipeline));
```

### Allocation-Conscious Design
- `Outcome<T>` is a struct
- `ResilienceContext` is pooled
- State parameters avoid closures
- Designed for performance-critical paths

## Installation

### Core Package
```bash
dotnet add package Resilion
```

### With Dependency Injection & Telemetry
```bash
dotnet add package Resilion.Extensions
```

### Rate Limiting Strategy
```bash
dotnet add package Resilion.RateLimiting
```

### HttpClient Integration
```bash
dotnet add package Resilion.Http
```

### Chaos Engineering
```bash
dotnet add package Resilion.Chaos
```

## Packages & Dependencies

| Package | Purpose | Dependencies |
|---------|---------|-------------|
| **Resilion** | Core library with all built-in strategies, metrics and spans | None |
| **Resilion.Extensions** | DI registration, pipeline registry, reload, `IConfiguration` binding, `ILogger` bridge for telemetry | Microsoft.Extensions.DependencyInjection.Abstractions, Microsoft.Extensions.Logging.Abstractions, Microsoft.Extensions.Options |
| **Resilion.RateLimiting** | Rate limiting strategy with multiple algorithms | System.Threading.RateLimiting |
| **Resilion.Http** | `HttpClient` / `IHttpClientFactory` resilience handlers, bindable from `IConfiguration` | Microsoft.Extensions.Http, Microsoft.Extensions.Configuration.Binder, Resilion.Extensions, Resilion.RateLimiting |
| **Resilion.Chaos** | Fault, outcome, latency and behavior injection for resilience testing | None |

## Strategies

### Retry

Automatically retry failed operations with customizable delay strategies.

```csharp
var pipeline = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
{
    MaxRetryAttempts = 3,
    Delay = RetryDelay.Exponential(TimeSpan.FromSeconds(1)),
    UseJitter = true,  // Decorrelated jitter (on by default)
}));
```

**Delay Strategies:**
- `Exponential` — Exponential backoff: 1s, 2s, 4s, 8s, ...
- `Linear` — Linear backoff: 1s, 2s, 3s, 4s, ...
- `Constant` — Fixed delay between retries
- `Custom` — Supply your own delay function

When the failure itself says how long to wait — a `Retry-After` header, say — set `DelayGenerator`:
it receives the outcome, and a non-null answer is used as the delay, unjittered. `null` falls back
to `Delay`. See [docs/retry.md](docs/retry.md#outcome-aware-delays).

**Result-Based Retry** on typed pipelines:

```csharp
var pipeline = Pipeline.Create<HttpResponseMessage>(b => b.AddRetry(
    new RetryStrategyOptions<HttpResponseMessage>
    {
        MaxRetryAttempts = 3,
        Delay = RetryDelay.Exponential(TimeSpan.FromSeconds(1)),
        ShouldHandle = outcome =>
            outcome.Exception is HttpRequestException
            || (outcome.TryGetResult(out var r) && (int)r.StatusCode >= 500),
    }));
```

**Use when:**
- Calling unreliable remote services
- Handling transient failures (network glitches, temporary outages)
- Need to respect rate limits with backoff

### Timeout

Enforce operation timeouts with cooperative cancellation.

```csharp
var pipeline = Pipeline.Create(b => b.AddTimeout(TimeSpan.FromSeconds(10)));
```

**Key Points:**
- Uses `CancellationToken` — the operation must observe it
- Perfect for async I/O operations
- Can be stacked (total timeout + per-attempt timeout)

**Use when:**
- Preventing indefinite hangs on remote calls
- Enforcing SLA boundaries
- Protecting against slow endpoints

### Circuit Breaker

Prevent cascading failures by stopping requests when failure rates are too high.

```csharp
var pipeline = Pipeline.Create(b => b.AddCircuitBreaker(new CircuitBreakerStrategyOptions
{
    FailureRatioThreshold = 0.5,      // Trip at 50% failure rate
    MinimumThroughput = 10,           // Need 10+ calls before evaluating
    SamplingDuration = TimeSpan.FromSeconds(30),
    BreakDuration = TimeSpan.FromSeconds(30),
}));
```

**States:**
- **Closed** — Normal operation, requests pass through
- **Open** — Too many failures, requests rejected immediately
- **Half-Open** — Testing if service has recovered

**Use when:**
- Protecting against cascading failures
- Integrating with dependent services
- Need fast-fail when a service is down

### Fallback

Provide a fallback value or action when operations fail.

```csharp
var pipeline = Pipeline.Create<string>(b => b.AddFallback(
    new FallbackStrategyOptions<string>
    {
        FallbackAction = "default-value",  // Static value
    }));

// Or with a function — From for a sync factory, FromAsync for an async one:
var pipeline = Pipeline.Create<string>(b => b.AddFallback(
    new FallbackStrategyOptions<string>
    {
        FallbackAction = FallbackAction<string>.From(context => GetCachedValue() ?? "default"),
    }));

// Or async:
var pipeline = Pipeline.Create<string>(b => b.AddFallback(
    new FallbackStrategyOptions<string>
    {
        FallbackAction = FallbackAction<string>.FromAsync(async context =>
            await GetCachedValueAsync(context.Context.CancellationToken) ?? "default"),
    }));
```

**Use when:**
- You have a sensible default to return
- Calling a secondary data source
- Providing degraded service instead of failure

### Rate Limiting

Control request throughput to prevent overload.

```csharp
using Resilion.RateLimiting;
using System.Threading.RateLimiting;

var limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
{
    PermitLimit = 10,
    QueueLimit = 0,  // Reject excess requests
});

var pipeline = Pipeline.Create(b => b.AddRateLimiter(
    new RateLimiterStrategyOptions { RateLimiter = limiter }));
```

**Built-in Limiters:**
- `ConcurrencyLimiter` — Limit concurrent operations
- `TokenBucketRateLimiter` — Token bucket algorithm
- `SlidingWindowRateLimiter` — Sliding window rate limiting
- Custom implementations via `System.Threading.RateLimiting`

**Use when:**
- Limiting load on a resource
- Protecting downstream services
- Controlling API consumption

### Hedging

Send duplicate requests if the first one is slow, returning the fastest response.

```csharp
var pipeline = Pipeline.Create<string>(b => b.AddHedging(
    new HedgingStrategyOptions<string>
    {
        MaxHedgedAttempts = 3,
        HedgingDelay = TimeSpan.FromSeconds(2),
    }));
```

**Hedging Delay:**
- `TimeSpan.Zero` — Fire all requests in parallel
- `TimeSpan.FromSeconds(2)` — Wait 2 seconds before sending next request
- `System.Threading.Timeout.InfiniteTimeSpan` — Sequential requests (no hedging, just fallback)

**Use when:**
- Reducing tail latency in latency-sensitive systems
- You can afford duplicate requests
- Calling idempotent endpoints

## Strategy Ordering (Canonical Pipeline)

Strategies execute **outermost to innermost**. The recommended order is:

```csharp
Pipeline.Create(b => b
    .AddRateLimiter(...)        // 1. Shed load FIRST
    .AddTimeout(TimeSpan.FromSeconds(30))            // 2. Total timeout across all retries
    .AddRetry(...)              // 3. Retry failures
    .AddCircuitBreaker(...)     // 4. Track per-attempt success/failure
    .AddTimeout(TimeSpan.FromSeconds(5)));           // 5. Per-attempt timeout
```

**Why this order?**
1. **Rate Limit** prevents the system from being overwhelmed
2. **Outer Timeout** sets a hard boundary for the entire operation
3. **Retry** gives transient failures a chance to succeed
4. **Circuit Breaker** protects downstream services and fast-fails when they're down
5. **Inner Timeout** per-request prevents individual attempts from hanging

Different use cases may require different orderings — this is the safe default.

## Dependency Injection

Register pipelines with Microsoft.Extensions.DependencyInjection:

```csharp
using Resilion.Extensions;

services.AddResiliencePipeline("http-api", b => b
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddTimeout(TimeSpan.FromSeconds(10)));

// Later, resolve — inject IPipelineProvider<string> rather than the full registry if you
// only need to retrieve pipelines, not register new ones:
var provider = serviceProvider.GetRequiredService<IPipelineProvider<string>>();
var pipeline = provider.GetPipeline("http-api");

var result = await pipeline.ExecuteAsync(
    async (client, ct) => await client.GetStringAsync(url, ct),
    httpClient);
```

Keyed resolution works too, with no Resilion-specific API:

```csharp
public sealed class ApiClient([FromKeyedServices("http-api")] Pipeline pipeline) { }
```

Pipelines can also be bound to `IOptionsMonitor<T>` and rebuilt when their configuration changes.
Two rules come with that, both load-bearing: **resolve a reloadable pipeline per call** rather than
caching it in a field, and **keyed injection never observes a reload**, because a keyed singleton
resolves once for the container's lifetime. See
[docs/dynamic-reload.md](docs/dynamic-reload.md), and
[docs/configuration.md](docs/configuration.md) for binding strategy options straight from
`appsettings.json` — chaos injection rates included, so a game day needs no deploy
([docs/chaos.md](docs/chaos.md#injection-rates-from-configuration)).

## HttpClient Integration

Wrapping `HttpClient` is the most common use for a resilience library, so it is one line:

```csharp
services.AddHttpClient("api").AddStandardResilienceHandler();
```

That adds rate limiting (off by default), a total timeout, retry, a circuit breaker and a
per-attempt timeout, retrying 5xx, 408, 429, `HttpRequestException` and `TimeoutRejectedException`.
A `Retry-After` header on a retried response is honoured: the retry waits as long as the server
asked instead of backing off blindly. `AddStandardHedgingHandler()` swaps retry for hedging, and `AddResilienceHandler(key, …)` takes a
pipeline you build yourself.
To extend the standard pipeline — with chaos injection, say — start one with
`AddStandardResilienceStrategies()` and add to it; it is the same code the standard handler runs.

Discarded responses are disposed for you, so a retry-heavy client does not exhaust its connection
pool. See [docs/http.md](docs/http.md) for `Retry-After`, request replay, hedging, what to catch,
and the known limitations.

## Telemetry

Resilion emits metrics on a `"Resilion"` `Meter` — retry attempts, circuit breaker state
changes, timeout expirations, fallback activations, hedging attempts, rate limiter
rejections and chaos injections — with zero overhead until something subscribes. See
[docs/telemetry.md](docs/telemetry.md) for the full instrument list and how to subscribe with
`MeterListener`, `dotnet-counters`, or OpenTelemetry.

Set `TelemetryOptions` on a builder to add tags to a pipeline's metrics, listen to its events or
change their severity. The core package has no logger. `Resilion.Extensions` adds
`AddLogging(ILogger)`, which logs each event at its severity.

## Supported .NET Versions

- **.NET 8.0+**

Resilion is built for modern .NET with full support for:
- Top-level statements
- Records and nullable reference types
- Async/await patterns
- Source generators (future features)

## Project Structure

```text
src/
  Resilion/                   Core library (zero dependencies)
  Resilion.Extensions/        DI, pipeline registry, reload, configuration binding
  Resilion.RateLimiting/      Rate limiting strategy
  Resilion.Http/              HttpClient integration (DelegatingHandler)
  Resilion.Chaos/             Chaos engineering strategies (zero dependencies)
tests/
  Resilion.Tests/             Core strategy and pipeline tests
  Resilion.Extensions.Tests/  DI and telemetry tests
  Resilion.Http.Tests/        HttpClient handler tests
  Resilion.Chaos.Tests/       Chaos strategy tests
benchmarks/
  Resilion.Benchmarks/        Performance benchmarks (BenchmarkDotNet)
samples/
  Resilion.Samples/           Real-world usage examples
docs/
  *.md                        Feature and architecture documentation
```

## Performance

Resilion is designed for high-performance, latency-sensitive scenarios:

- Struct-based `Outcome<T>` avoids allocating on the result path
- Pooled `ResilienceContext` for request-scoped state
- `ResilienceContextPool` trades ~14ns of bookkeeping for eliminating a 72-byte allocation per context
- Benchmarks included (see `benchmarks/` folder)

### Benchmark summary

Measured on an Apple M4 Pro against Polly.Core 8.5.2, same pipeline shapes both sides, BenchmarkDotNet `--job medium` ([full results](benchmarks/results/README.md)):

| Scenario | Resilion | Polly.Core | Notes |
|----------|---------:|-----------:|-------|
| Empty pipeline | 80 ns / 96 B | 69 ns / 0 B | The 96 B is the per-call wrapper around your delegate; Polly's happy path is allocation-free |
| Single retry (happy path) | 128 ns / 120 B | 180 ns / 0 B | Resilion faster in wall-clock time despite allocating |
| Composite (Timeout+Retry+CB+Timeout) | 395 ns / 192 B | 755 ns / 0 B | The realistic multi-strategy shape most apps run; timeouts reuse their cancellation source and timer |
| Same pipeline, **sync** execution | 57 ns / 120 B | — | Real sync path — no `Task` machinery |

These are zero-latency numbers: every call completes synchronously, which is where per-strategy
allocation shows most. Under ~1 ms of simulated backend latency the picture reverses — through the
standard HTTP handlers, Resilion allocates 3.94 KB per in-flight call to Polly's 5.37 KB and is
faster (21.3 vs 23.3 μs/op at 64 in flight). See
[benchmarks/results](benchmarks/results/README.md#under-realistic-latency-and-concurrently-future-plans-4).

Those latency figures were measured before timeouts were pooled, so they include each timeout's
cancellation source and timer; they have not been re-run since.

The composite figure fell from 832 B to 192 B when timeouts started reusing their cancellation
source and timer. A timeout still registers on the incoming token when it can be cancelled, which
a timeout nested inside another always is. One behaviour comes with the reuse: a timeout's token is
handed to later executions once its own has finished, so background work should not keep
`context.CancellationToken`. See
[docs/tradeoffs.md](docs/tradeoffs.md#a-pooled-timeout-token-outlives-its-execution).

Resilion is faster wall-clock on the retry and composite shapes; on an empty pipeline Polly is
faster (69 ns to Resilion's 80 ns). Resilion's remaining happy-path allocation is a fixed per-call
cost — the wrapper around your delegate, plus what individual strategies need (a timeout's
registration on a cancellable token, a rate limiter's lease) — not a cost per strategy: on the pre-composed chain, the chain
itself allocates nothing per strategy ([docs/architecture.md](docs/architecture.md#per-call-pipeline-overhead-the-pre-composed-chain)).
Some executions take the older closure path instead, which allocates per strategy: pipelines
containing a custom strategy or composed with `AddPipeline`, and a caller-owned context once an
`ExecuteOutcomeAsync` on it has suspended — every later call on that context too, until it goes
back to the pool.
If your workload does any real I/O per call — the overwhelmingly common case — this difference is
unlikely to be your bottleneck; if you're pushing hundreds of thousands of allocation-sensitive
calls/sec with no I/O, benchmark your own shape before choosing.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for guidelines on:
- Code style and standards
- Testing requirements
- PR expectations
- Building and running tests locally

## License

[Apache-2.0](LICENSE)

---

**Built for developers who care about reliability.**
