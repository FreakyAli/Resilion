# HttpClient Integration

`Resilion.Http` wires a Resilion pipeline into `HttpClient` through `IHttpClientFactory`.

```bash
dotnet add package Resilion.Http
```

## Quick start

```csharp
services.AddHttpClient("api").AddStandardResilienceHandler();
```

That gives the client, outermost first:

| | Strategy | Default |
|---|---|---|
| 1 | Rate limiter | **off** — see [Rate limiting](#rate-limiting) |
| 2 | Total request timeout | 30 seconds, across all attempts |
| 3 | Retry | 3 retries — 4 sends including the initial one — jittered exponential backoff from 2s |
| 4 | Circuit breaker | 10% failure ratio over 30s, minimum throughput 100, break 5s |
| 5 | Per-attempt timeout | 10 seconds |

Retry and the circuit breaker treat a call as failed when it throws `HttpRequestException` or
`TimeoutRejectedException`, or returns 5xx, 408, or 429.

## Adjusting the defaults

Use a `with` expression to change one thing, rather than replacing the record:

```csharp
services.AddHttpClient("api").AddStandardResilienceHandler(o =>
{
    o.Retry = o.Retry with { MaxRetryAttempts = 5 };
    o.AttemptTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(3) };
});
```

Replacing a record wholesale is also safe. If you leave `ShouldHandle` null, the HTTP transient
predicate is substituted when the pipeline is built, so this still retries 5xx:

```csharp
o.Retry = new RetryStrategyOptions<HttpResponseMessage> { MaxRetryAttempts = 5 };
```

Set `ShouldHandle` explicitly to override that — including to handle exceptions only.

## Retry-After

The standard handler honours a `Retry-After` header on any response it retries — typically 429
and 503. `Retry-After: 120` waits 120 seconds; an HTTP-date waits until that time, measured
against the response's own `Date` header when it has one so client/server clock skew cancels
out. The wait is used exactly, without jitter. A response without the header falls back to the
configured exponential backoff.

Two things to know:

- **`TotalRequestTimeout` still applies.** A server asking for a 10-minute wait against the default
  30-second total timeout produces a `TimeoutRejectedException`, not a 10-minute hang. Set
  `o.Retry = o.Retry with { MaxDelay = … }` to cap what a server can ask for.
- **To opt out**, set `DelayGenerator = _ => null`. Replacing `o.Retry` wholesale does *not* opt
  out: like `ShouldHandle`, a null `DelayGenerator` gets the HTTP default when the pipeline is built.

`AddStandardResilienceStrategies` applies it too. In a retry you build yourself with
`AddResilienceHandler`, assign it explicitly:

```csharp
pb.AddRetry(new RetryStrategyOptions<HttpResponseMessage>
{
    ShouldHandle = HttpResiliencePredicates.IsTransient,
    DelayGenerator = HttpRetryAfter.GetDelay,
});
```

`HttpRetryAfter.GetDelay(HttpResponseMessage?)` is also there if you just want the parsed value.

## Service provider

There is an overload taking the service provider, for pulling configuration or loggers in:

```csharp
services.AddHttpClient("api").AddStandardResilienceHandler((o, sp) =>
    o.Retry = o.Retry with { MaxRetryAttempts = sp.GetRequiredService<IOptions<ApiOptions>>().Value.Retries });
```

That provider is the **root** one. Resolving a scoped service from it is a captive dependency;
resolve singletons only.

### Validation

`AttemptTimeout` longer than `TotalRequestTimeout` throws — it could never fire. Options are
validated when the pipeline is first built, which happens when `IHttpClientFactory` constructs the
handler chain, so a misconfiguration surfaces at `CreateClient` rather than on the first send.

## From configuration

Both standard handlers take an `IConfigurationSection`:

```json
{
  "Resilience": {
    "Api": {
      "TotalRequestTimeout": { "Timeout": "00:01:00" },
      "Retry": { "MaxRetryAttempts": 5, "Delay": { "Kind": "Exponential", "BaseDelay": "00:00:01" } },
      "CircuitBreaker": { "BreakDuration": "00:00:30" },
      "AttemptTimeout": { "Timeout": "00:00:05" },
      "RequestReplay": "CloneRequest"
    }
  }
}
```

```csharp
services.AddHttpClient("api")
    .AddStandardResilienceHandler(configuration.GetSection("Resilience:Api"));
```

The section's shape is `HttpStandardResilienceConfiguration`, or `HttpStandardHedgingConfiguration`
for `AddStandardHedgingHandler`, which has `Hedging` in place of `Retry` and no `RequestReplay`.
Both are in `Resilion.Http.Configuration` and are built from the strategy configuration classes in
[configuration.md](configuration.md).

- **Missing keys keep the HTTP defaults**, not the strategy classes' generic ones. Setting only
  `Retry:MaxRetryAttempts` keeps the 2 second backoff and the 10% circuit breaker. A missing
  section is the defaults throughout.
- **Delegates survive.** The values are copied onto the options with `with` expressions, so the
  transient-status predicate and `Retry-After` still apply.
- **`TimeProvider` and `RateLimiter` are code-only**, and so are predicates and event handlers.
  Add them with the overload that takes a `configure` delegate, which runs after the section:

```csharp
services.AddHttpClient("api").AddStandardResilienceHandler(
    configuration.GetSection("Resilience:Api"),
    o => o.Retry = o.Retry with { OnRetry = e => { log(e); return default; } });
```

- **No reload.** The section is read when the client's pipeline is built, and that pipeline is
  cached. A changed value applies only once the pipeline is rebuilt.

The binding notes in [configuration.md](configuration.md#binding-notes) apply here too, in
particular: always write a `TimeSpan` in full, because `"5"` binds as five days.

## Rate limiting

Off by default, which differs from `Microsoft.Extensions.Http.Resilience` 8.x (it enabled a
1000-permit concurrency limiter; 9.x removed it again).

A `RateLimiter`'s lifetime belongs to whoever created it — the pipeline never disposes one — so
enabling it by default would mean this package silently owning a limiter and throttling any
application above its permit count. Opt in and keep ownership:

```csharp
services.AddSingleton(new ConcurrencyLimiter(new ConcurrencyLimiterOptions
{
    PermitLimit = 1000,
    QueueLimit = 0,
}));

services.AddHttpClient("api").AddStandardResilienceHandler((o, sp) =>
    o.RateLimiter = new RateLimiterStrategyOptions
    {
        RateLimiter = sp.GetRequiredService<ConcurrencyLimiter>(),
    });
```

## Hedging

For latency-sensitive calls to **idempotent** endpoints. Replaces retry with hedging: if the first
attempt has not answered within the delay, a second is issued and the first answer wins.

```csharp
services.AddHttpClient("api").AddStandardHedgingHandler(o =>
    o.Hedging = o.Hedging with { MaxHedgedAttempts = 3, HedgingDelay = TimeSpan.FromSeconds(1) });
```

`HedgingDelay` selects the mode: `TimeSpan.Zero` fires every attempt at once, a positive value
waits that long unless an earlier attempt finishes first, and `Timeout.InfiniteTimeSpan` runs them
strictly in sequence.

This handler **always clones the request**, so it always buffers the body in memory. Don't use it
for large or streaming uploads.

### Routing attempts to other endpoints

By default every attempt targets the original URI. `RouteAttempt` chooses a URI per attempt, so a
hedge can go to another replica or region:

```csharp
var replicas = new[] { "eu.api.test", "us.api.test" };

services.AddHttpClient("api").AddStandardHedgingHandler(o =>
{
    o.Hedging = o.Hedging with { MaxHedgedAttempts = 3 };
    o.RouteAttempt = args => args.AttemptNumber == 0
        ? null
        : new UriBuilder(args.Request.RequestUri!) { Host = replicas[args.AttemptNumber - 1] }.Uri;
});
```

- **`AttemptNumber`** is 0 for the primary request, then 1, 2, … in the order attempts begin.
  It counts every attempt the handler sends for one call, so a retry composed around hedging
  continues the count.
- **Return `null`** to keep the original URI, an absolute URI to go elsewhere, or a relative one to
  resolve against the original.
- **Replace the host rather than combining URIs.** `new Uri(replica, request.PathAndQuery)` is not
  safe: a path that starts with `//` is read as a new host, so the request could choose where it
  goes. `UriBuilder` keeps the path and query and sets only the host.
- **Only the attempt's clone changes.** The caller's request keeps its URI, and the response's
  `RequestMessage` is the caller's request as usual. Headers are copied as they are, including an
  explicit `Host` header.
- **A throwing function fails that attempt** like any other exception.
- **The circuit breaker is shared** by all endpoints: failures on one count against all of them.
- It also works when `AddStandardHedgingStrategies` is composed into `AddResilienceHandler`, and
  under synchronous `Send` in sequential mode.

## Custom pipelines

```csharp
services.AddHttpClient("api").AddResilienceHandler("my-pipeline", pb => pb
    .AddTimeout(TimeSpan.FromSeconds(20))
    .AddRetry(new RetryStrategyOptions<HttpResponseMessage>
    {
        MaxRetryAttempts = 2,
        ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
            .Handle<HttpRequestException>()
            .HandleResult(r => r.StatusCode == HttpStatusCode.ServiceUnavailable),
    }));
```

Several handlers can be added to one client under different keys; they nest in registration order,
outermost first. Registering the same key twice on the same client throws at registration time.

### Extending the standard pipeline

To keep the standard pipeline *and* add to it — chaos injection being the usual reason — start a
custom pipeline with `AddStandardResilienceStrategies()` (or `AddStandardHedgingStrategies()`) and
add after it:

```csharp
services.AddHttpClient("api").AddResilienceHandler("api-chaos", b => b
    .AddStandardResilienceStrategies(o => o.Retry = o.Retry with { MaxRetryAttempts = 5 })
    .AddChaosOutcome(new ChaosOutcomeStrategyOptions<HttpResponseMessage>
    {
        InjectionRate = 0.1,
        OutcomeGenerator = _ => Outcome<HttpResponseMessage>.FromResult(
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
    }));   // added last = innermost, so the standard retry sees the injected 503
```

These are the same code `AddStandardResilienceHandler` and `AddStandardHedgingHandler` run, not a
copy: same strategies, same order, same HTTP defaults (transient predicate, `Retry-After`), same
validation. What you add afterwards sits innermost, inside the attempt timeout. The differences
are those of `AddResilienceHandler` itself:

- **Request replay is the handler's `requestReplay` argument**, not `o.RequestReplay`. Setting the
  option inside the configure delegate throws, rather than being silently ignored:
  `AddResilienceHandler("std", b => b.AddStandardResilienceStrategies(), HttpRequestReplay.CloneRequest)`.
- **`AddStandardHedgingStrategies` requires `CloneRequest`**, as the hedging handler always clones;
  under `ReuseRequest` it throws.
- **`o.TimeProvider` applies to the standard strategies only.** Set `b.TimeProvider` to change the
  clock for the whole pipeline. (A `TimeProvider` registered in DI seeds both.)
- **Telemetry is named `<client>/<key>`**, not `<client>/standard`.

The two building blocks are extensions on `PipelineBuilder<HttpResponseMessage>` in the
`Resilion.Http` namespace, so they also work in a pipeline built outside any handler — where
request replay simply does not apply.

## Request replay

Controls whether each attempt sends your request or a copy.

| Mode | Behaviour | Use when |
|---|---|---|
| `ReuseRequest` *(default)* | Every attempt sends your original instance. No buffering, no overhead. | Content is replayable, or there is none |
| `CloneRequest` | Body is buffered once; every attempt gets an independent clone. | Content is not replayable, or an inner handler mutates the request |

Replayable content means `StringContent`, `ByteArrayContent`, `JsonContent`,
`FormUrlEncodedContent`, or no content. `StreamContent` over a non-seekable stream **cannot** be
sent twice, and an inner handler that *adds* rather than sets a header — some auth handlers do —
throws on the second attempt. Either case needs `CloneRequest`:

```csharp
services.AddHttpClient("api")
    .AddStandardResilienceHandler(o => o.RequestReplay = HttpRequestReplay.CloneRequest);
```

`CloneRequest` buffers the **entire** body in memory. The hedging handler always clones, because
concurrent attempts cannot share one `HttpRequestMessage`.

## Response disposal

Responses from attempts that lose — a retried 500, a hedged straggler — are disposed for you. An
undisposed response holds its connection, so without this a retry-heavy client exhausts the pool.

*When* depends on the pipeline, and is decided by asking it
(`Pipeline.MayRunAttemptsConcurrently`). If its attempts can never overlap — retry, the standard
pipeline, sequential hedging, anything built only from built-in strategies other than parallel or
latency hedging — a discarded response is disposed as soon as the next attempt starts. That is after the retry
delay, so it still holds its connection through the backoff, but not through the attempts after. If they can — parallel or latency hedging, or a
custom strategy the library cannot inspect — disposal waits until the call completes, since
another attempt may still be reading. Nothing leaks either way.

The response you receive is yours; dispose it as usual.

## What to catch

Resilion's exceptions propagate unchanged, matching Polly's handler. They are **not** translated
into `HttpRequestException` or `TaskCanceledException`:

| Exception | Means |
|---|---|
| `TimeoutRejectedException` | An attempt, or the whole operation, exceeded its timeout |
| `CircuitBrokenException` | The circuit is open; the call was rejected without being sent |
| `RateLimitRejectedException` | The rate limiter rejected the call |
| `HttpRequestException` | A transport failure that survived all retries |

A 5xx that survives every retry is **returned**, not thrown — it is a response.

Generated clients that only catch `HttpRequestException` will see types they do not expect.

## Telemetry

Metrics and spans carry `pipeline.name = "<client>/<kind>"` (for example `api/standard`; an
`AddResilienceHandler` pipeline uses its key, as in `api/api-chaos`) and
`operation.key` set to the HTTP method. The method, not the URI — a URI would make the tag's
cardinality unbounded. See [telemetry.md](telemetry.md).

From a strategy callback, `context.GetRequestMessage()` returns the current attempt's request.

## Testing

Register a `TimeProvider` and the whole pipeline uses it:

```csharp
var time = new FakeTimeProvider();
services.AddSingleton<TimeProvider>(time);
services.AddHttpClient("api")
    .ConfigurePrimaryHttpMessageHandler(() => stubHandler)
    .AddStandardResilienceHandler();
```

Setting `o.TimeProvider` explicitly wins over the container. See [testing.md](testing.md).

## Handler ordering

`AddHttpMessageHandler` composes outermost-first. A handler that must run **per attempt** — token
refresh, per-try logging — goes *after* the resilience handler; one that must run **once** goes
before it.

## Synchronous `Send`

`HttpClient.Send` goes through the pipeline exactly as `SendAsync` does — retries, timeouts,
circuit breaker, rate limiter, `Retry-After`, request replay and response disposal — on the
synchronous path all the way down: each attempt calls the inner handler's own `Send`, and nothing
blocks on a task. Retry waits are measured by the pipeline's `TimeProvider`, so a
`FakeTimeProvider` drives them in tests.

Three cases still refuse, loudly, rather than quietly doing something weaker:

- **`AddStandardHedgingHandler` in parallel or latency mode** (latency, 2 s, is the default) or with
  a `HedgingDelayGenerator` throws `NotSupportedException`. Synchronous hedging can only run one
  attempt after another, which would silently remove the hedge. Use `SendAsync`, or set
  `Hedging.HedgingDelay = Timeout.InfiniteTimeSpan` for sequential hedging, which `Send` supports.
  The check runs before a rate-limiter permit is taken or the body is buffered.
- **A custom `AddResilienceHandler` pipeline with non-sequential hedging** — including one built
  from `AddStandardHedgingStrategies` — throws core's `InvalidOperationException` ("Parallel and
  latency hedging modes require async execution"). The handler cannot inspect a pipeline you
  built, so the strategy's own guard is what fires. Nothing is sent.
- **`CloneRequest` with content that has no synchronous serializer.** Cloning on `Send` buffers the
  body with `HttpContent.CopyTo`, the same synchronous serialization `SocketsHttpHandler.Send` uses
  to transmit it. Every built-in content type supports it; a custom `HttpContent` that does not
  throws the BCL's `NotSupportedException` before anything is sent — as it would on a plain
  `HttpClient.Send` with no handler at all. Note also that, unlike `SendAsync`, cloning on `Send`
  does not leave the original content buffered, so a non-seekable `StreamContent` on your request
  is consumed.

Every inner handler must itself support `Send`; the default `HttpMessageHandler.Send` throws.
`Send` does not deadlock under a `SynchronizationContext`.

## Known limitations

- **No per-endpoint circuit breakers.** `RouteAttempt` spreads attempts over endpoints, but one
  circuit breaker covers them all.
- **No per-request configuration.** The pipeline is built once per client and cached, and a
  configuration section is not reloaded when it changes.
