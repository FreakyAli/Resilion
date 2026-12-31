# Migrating from Polly

A concept-by-concept and code-by-code map from Polly v8 (`Polly.Core`) to Resilion. This is the
fastest path if you already know Polly.

## Concept mapping

| Polly | Resilion | Notes |
|-------|----------|-------|
| `ResiliencePipeline` | `Pipeline` / `Pipeline<TResult>` | Resilion splits non-generic (exception-only) and typed (result-based) pipelines into distinct types instead of one generic-only pipeline. |
| `ResiliencePipelineBuilder` / `ResiliencePipelineBuilder<T>` | `PipelineBuilder` / `PipelineBuilder<TResult>` | Same split as above. Both inherit shared behavior from `PipelineBuilderBase`. |
| `new ResiliencePipelineBuilder().Add...().Build()` | `Pipeline.Create(b => b.Add...)` | Static factory instead of `new` + fluent `Build()`. |
| `RetryStrategyOptions` (Delay + BackoffType + UseJitter) | `RetryStrategyOptions` (`Delay = RetryDelay.___`) | `RetryDelay` is a discriminated union (`Constant`/`Linear`/`Exponential`/`Custom`) — mutually exclusive by construction, no silent overrides between properties. |
| `RetryStrategyOptions.DelayGenerator` | `RetryStrategyOptions.DelayGenerator` | Same idea, synchronous: `Func<RetryDelayGeneratorArgs<T>, TimeSpan?>`. Non-null wins over `Delay` and is not jittered; `null` falls back. |
| `CircuitBreakerStrategyOptions.FailureRatio` | `CircuitBreakerStrategyOptions.FailureRatioThreshold` | Same concept, renamed for clarity. |
| `Func<Args, ValueTask>` callbacks (`OnRetry`, `OnOpened`, ...) | `ResilienceEventHandler<TArgs>` | Same shape — a delegate returning `ValueTask` — so a Polly callback ports across unchanged. Lambdas, method groups and `async` lambdas all convert. |
| `FallbackAction` (always a delegate) | `FallbackAction<TResult>` | Implicit conversion from a constant value, a sync factory, *or* an async factory — pick whichever fits, the compiler resolves it. |
| `ResiliencePipelineRegistry<TKey>` | `ResiliencePipelineRegistry<TKey>` (same name) | Resilion additionally exposes `IPipelineProvider<TKey>` — a read-only view for consumers that only retrieve pipelines, never register them. |
| `Microsoft.Extensions.Http.Resilience` | `Resilion.Http` | `AddStandardResilienceHandler()`, `AddStandardHedgingHandler()` and `AddResilienceHandler(key, ...)` on `IHttpClientBuilder`, under the same names. See [HTTP](#http-migrating-from-microsoftextensionshttpresilience) below. |
| `AddResilienceEnricher()`, `TelemetryListeners`, `SeverityProvider` | `builder.TelemetryOptions` (`ResilionTelemetryOptions`) | Per pipeline, set on the builder. Enrichers are `c => c.AddTag(...)` delegates; `AddLogging(ILogger)` in `Resilion.Extensions` is the logging bridge. See [telemetry.md](telemetry.md#enrichment-listeners-and-severity). |
| Sync via `.Execute(...)` (sync-over-async under the hood for some strategies) | `Execute(...)` (true sync — a blocking wait driven by `TimeProvider`, no `Task` wrapping) | See `docs/architecture.md`'s "Sync vs async" section. |

## Before/after: the five most common patterns

### 1. Basic retry with exponential backoff

```csharp
// Polly
var pipeline = new ResiliencePipelineBuilder()
    .AddRetry(new Polly.Retry.RetryStrategyOptions
    {
        MaxRetryAttempts = 3,
        Delay = TimeSpan.FromSeconds(1),
        BackoffType = DelayBackoffType.Exponential,
        UseJitter = true,
    })
    .Build();
```

```csharp
// Resilion
var pipeline = Pipeline.Create(b => b.AddRetry(new RetryStrategyOptions
{
    MaxRetryAttempts = 3,
    Delay = RetryDelay.Exponential(TimeSpan.FromSeconds(1)),
    UseJitter = true,
}));
```

### 2. Retry + circuit breaker composite

```csharp
// Polly
var pipeline = new ResiliencePipelineBuilder()
    .AddRetry(new Polly.Retry.RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddCircuitBreaker(new Polly.CircuitBreaker.CircuitBreakerStrategyOptions
    {
        FailureRatio = 0.5,
        MinimumThroughput = 10,
    })
    .Build();
```

```csharp
// Resilion — same ordering matters here too: Retry outside CircuitBreaker,
// so the breaker only sees the final outcome of each retried call, not every attempt.
var pipeline = Pipeline.Create(b => b
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddCircuitBreaker(new CircuitBreakerStrategyOptions
    {
        FailureRatioThreshold = 0.5,
        MinimumThroughput = 10,
    }));
```

### 3. Timeout (total + per-attempt)

```csharp
// Polly
var pipeline = new ResiliencePipelineBuilder()
    .AddTimeout(TimeSpan.FromSeconds(30))
    .AddRetry(new Polly.Retry.RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddTimeout(TimeSpan.FromSeconds(5))
    .Build();
```

```csharp
// Resilion — identical shape
var pipeline = Pipeline.Create(b => b
    .AddTimeout(TimeSpan.FromSeconds(30))   // Total timeout across all retries
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddTimeout(TimeSpan.FromSeconds(5)));  // Per-attempt timeout
```

### 4. DI registration and injection

```csharp
// Polly
services.AddResiliencePipeline("http-api", builder => builder
    .AddRetry(new Polly.Retry.RetryStrategyOptions { MaxRetryAttempts = 3 }));

var pipeline = serviceProvider.GetRequiredService<ResiliencePipelineProvider<string>>()
    .GetPipeline("http-api");
```

```csharp
// Resilion
services.AddResiliencePipeline("http-api", b => b
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 }));

var pipeline = serviceProvider.GetRequiredService<IPipelineProvider<string>>()
    .GetPipeline("http-api");
```

### 5. Typed pipeline with result-based fallback

```csharp
// Polly
var pipeline = new ResiliencePipelineBuilder<HttpResponseMessage>()
    .AddFallback(new Polly.Fallback.FallbackStrategyOptions<HttpResponseMessage>
    {
        FallbackAction = _ => Outcome.FromResultAsValueTask(cachedResponse),
    })
    .Build();
```

```csharp
// Resilion — FallbackAction accepts a constant, a sync factory, or an async factory directly,
// via implicit conversion, instead of one delegate shape for every case.
var pipeline = Pipeline.Create<HttpResponseMessage>(b => b.AddFallback(
    new FallbackStrategyOptions<HttpResponseMessage>
    {
        FallbackAction = cachedResponse, // implicit conversion from a constant value
    }));
```

## Key differences to internalize

- **`RetryDelay` discriminated union vs. Polly's `BackoffType` enum + separate properties.** In Polly, `Delay`, `BackoffType` and `UseJitter` are independent properties that combine into one schedule. In Resilion, `RetryDelay.Constant/Linear/Exponential/Custom` are mutually exclusive by construction — there's exactly one way to express the schedule. `DelayGenerator` exists in both; Resilion's is synchronous (`TimeSpan?`, not `ValueTask<TimeSpan?>`), and its precedence over `Delay` is documented in [retry.md](retry.md#outcome-aware-delays).
- **Callbacks are the same shape as Polly's.** `ResilienceEventHandler<TArgs>` is a delegate
  returning `ValueTask`, so a Polly callback ports across unchanged:

  ```csharp
  // Polly
  OnRetry = args => { logger.LogWarning("retry {Attempt}", args.AttemptNumber); return default; }

  // Resilion — identical
  OnRetry = e => { logger.LogWarning("retry {Attempt}", e.AttemptNumber); return default; }
  ```


  Both libraries behave identically here since 1.0.
- **`FallbackAction<T>` implicit conversion** — a constant, a sync factory (`Func<Outcome<T>, T>`), or an async factory (`Func<Outcome<T>, ValueTask<T>>`) all convert implicitly. Pick whichever shape your fallback logic naturally has.
- **True sync execution, not sync-over-async.** Resilion's `Execute()` path uses real synchronous primitives (a cancellation-aware blocking wait) rather than blocking on an async path. This matters for ASP.NET Framework, WinForms/WPF, and any code that can't safely use `.GetAwaiter().GetResult()`.
- **`Pipeline.Create()` static factory** vs. `new ResiliencePipelineBuilder().Build()` — a small ergonomic difference, but it's the idiomatic entry point throughout Resilion's docs and samples.

## HTTP: migrating from `Microsoft.Extensions.Http.Resilience`

`Resilion.Http` covers the same ground, under the same method names, on the same
`IHttpClientBuilder`. Most registrations port across as-is; the way you *configure* them does not.
See [http.md](http.md) for the package's own documentation.

```bash
dotnet add package Resilion.Http
```

| `Microsoft.Extensions.Http.Resilience` | `Resilion.Http` | Notes |
|-------|----------|-------|
| `AddStandardResilienceHandler()` | `AddStandardResilienceHandler()` | Same name, same receiver. Up to five strategies, outermost first: rate limiter (disabled by default — opt in by setting `HttpStandardResilienceOptions.RateLimiter`), total request timeout, retry, circuit breaker, per-attempt timeout. |
| `AddStandardHedgingHandler()` | `AddStandardHedgingHandler()` | Hedging in place of retry. Returns `IHttpClientBuilder` for chaining, not a routing builder — see the differences below. |
| `AddResilienceHandler(name, builder => ...)` | `AddResilienceHandler(key, pb => ...)` | `pb` is a `PipelineBuilder<HttpResponseMessage>`. The key must be unique within the client; registering it twice throws at registration time rather than on first resolve. |
| `HttpStandardResilienceOptions.{RateLimiter, TotalRequestTimeout, Retry, CircuitBreaker, AttemptTimeout}` | `HttpStandardResilienceOptions` — the same five property names | The container is a mutable class in both libraries. Each *leg* is a Resilion options `record`, so you assign a new one instead of mutating it — see below. |
| `HttpStandardHedgingOptions.Hedging` | `HttpStandardHedgingOptions.Hedging` | A `HedgingStrategyOptions<HttpResponseMessage>` record. |
| `HttpClientResiliencePredicates.IsTransientHttpFailure` | `HttpResiliencePredicates.IsTransient` | Same definition — 5xx, 408, 429, `HttpRequestException`, `TimeoutRejectedException`. `IsTransientStatusCode` and `IsTransientException` are exposed separately. |
| `ResilienceHandlerContext.ServiceProvider` | the `(options, IServiceProvider)` overload | `AddStandardResilienceHandler((o, sp) => ...)`, `AddStandardHedgingHandler((o, sp) => ...)` and `AddResilienceHandler(key, (pb, sp) => ...)` all exist. That provider is the **root** one, so resolve singletons only — a scoped service taken from it is a captive dependency. |

### The one that will not compile: `with`, not mutation

This is the change most likely to stop a migration dead. Polly's leg options are mutable classes,
so you set properties on them in place. Resilion's are `record` types with `init` properties, so
you replace the record:

```csharp
// Polly
services.AddHttpClient("api").AddStandardResilienceHandler(o =>
{
    o.Retry.MaxRetryAttempts = 5;
    o.AttemptTimeout.Timeout = TimeSpan.FromSeconds(3);
});
```

```csharp
// Resilion
services.AddHttpClient("api").AddStandardResilienceHandler(o =>
{
    o.Retry = o.Retry with { MaxRetryAttempts = 5 };
    o.AttemptTimeout = o.AttemptTimeout with { Timeout = TimeSpan.FromSeconds(3) };
});
```

Replacing a leg wholesale is safe too. A null `ShouldHandle` has
`HttpResiliencePredicates.IsTransient` substituted when the pipeline is built, so this still
retries 5xx rather than silently dropping to the exception-only default:

```csharp
o.Retry = new RetryStrategyOptions<HttpResponseMessage> { MaxRetryAttempts = 5 };
```

Set `ShouldHandle` explicitly to override that — including to handle exceptions only.

### Differences that change behaviour

- **The rate limiter is off by default.** `Microsoft.Extensions.Http.Resilience` 8.x enabled a
  1000-permit concurrency limiter; 9.x removed it again. Resilion never enables one, because a
  `RateLimiter`'s lifetime belongs to whoever created it and the pipeline never disposes one. If
  you were relying on the 8.x default, register a limiter and opt in — see
  [http.md](http.md#rate-limiting).
- **`Retry-After` is honoured, like Polly's.** The standard handler waits as long as a retried
  response's `Retry-After` header asks, without jitter, falling back to exponential backoff when
  there is none. Opt out with `DelayGenerator = _ => null`. See [http.md](http.md#retry-after).
- **Synchronous `HttpClient.Send` works, except with non-sequential hedging.** The standard
  handler runs the full pipeline synchronously, and so does a custom pipeline whose strategies all
  support synchronous execution. `AddStandardHedgingHandler` throws `NotSupportedException` from
  `Send` unless hedging is sequential, because synchronous hedging cannot overlap attempts; a
  custom pipeline containing parallel or latency hedging throws `InvalidOperationException` for the
  same reason. See [http.md](http.md#synchronous-send).
- **Per-endpoint hedging is a function, not endpoint groups.** Polly's `AddStandardHedgingHandler()`
  returns a builder with ordered or weighted endpoint groups. Resilion has
  `HttpStandardHedgingOptions.RouteAttempt`, a function from the attempt number to a URI, and one
  circuit breaker for all endpoints rather than one each. The hedging handler always clones the
  request, so it always buffers the body. See [http.md](http.md#routing-attempts-to-other-endpoints).
- **`IConfiguration` binding takes a section, not the options type.** Polly binds
  `HttpStandardResilienceOptions` directly. Resilion's options hold delegates, so the handlers take
  an `IConfigurationSection` shaped like `HttpStandardResilienceConfiguration` instead. The
  top-level keys match the options' property names. See [http.md](http.md#from-configuration).

Exceptions behave the same in both: `TimeoutRejectedException`, `CircuitBrokenException` and
`RateLimitRejectedException` propagate unchanged rather than being wrapped in
`HttpRequestException`, and a 5xx that survives every retry is returned, not thrown.

## Not yet available

Resilion is younger than Polly and doesn't yet have feature parity in every area. If you depend
on one of these today, Polly remains the better fit until Resilion catches up:

| Feature | Status |
|---------|--------|
| Dedicated testing package (`Resilion.Testing`) | Deferred — `CircuitBreakerStateProvider` and a public `Pipeline.Name` shipped instead |
| Synchronous `HttpClient.Send` on the *hedging* handler (parallel/latency modes) | Not planned — sync hedging cannot overlap attempts |
| Ordered or weighted endpoint groups, and a circuit breaker per endpoint | Not planned — `RouteAttempt` routes each attempt ([http.md](http.md#routing-attempts-to-other-endpoints)) |

See [future-plans.md](future-plans.md) for the full roadmap and [comparison-with-polly.md](comparison-with-polly.md) for an honest side-by-side on where each library is stronger today.
