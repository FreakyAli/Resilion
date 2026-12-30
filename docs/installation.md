# Installation

## The short version

Add one package and you're done:

```xml
<ItemGroup>
    <PackageReference Include="Resilion" Version="0.1.0" />
</ItemGroup>
```

This gives you retry, circuit breaker, timeout, fallback, and hedging — zero external dependencies.

---

## Package decision guide

| Package | When to install |
|---------|----------------|
| `Resilion` | Always — core library with all built-in strategies, zero dependencies |
| `Resilion.RateLimiting` | When you need rate limiting (wraps `System.Threading.RateLimiting`) |
| `Resilion.Http` | When you call HTTP APIs through `IHttpClientFactory` or `HttpClient` |
| `Resilion.Extensions` | When you use DI (`IServiceCollection`) for dependency injection |
| `Resilion.Chaos` | When you want to verify your resilience works by injecting faults, latency or bad results |

> **OpenTelemetry metrics**: The `ResilionTelemetry` meter is defined in the core `Resilion` package and can be consumed independently. The `Resilion.Extensions` package provides convenient integration with `IServiceCollection` for DI-based registration.

---

## Dependency graph

```text
Resilion                      (zero dependencies)
  ↑
  ├── Resilion.RateLimiting   + System.Threading.RateLimiting
  │
  ├── Resilion.Extensions     + Microsoft.Extensions.DependencyInjection.Abstractions
  │                           + Microsoft.Extensions.Logging.Abstractions
  │                           + Microsoft.Extensions.Options
  │
  ├── Resilion.Http           + Microsoft.Extensions.Http
  │                           + Microsoft.Extensions.Configuration.Binder
  │                           + Resilion.Extensions, Resilion.RateLimiting
  │
  └── Resilion.Chaos          (no further dependencies)
```

Every satellite package references `Resilion` — NuGet pulls it in transitively, so installing one
is enough.

`Resilion.Http` depends on `Resilion.RateLimiting` even though **its rate limiter is off by
default**, because `HttpStandardResilienceOptions.RateLimiter` is typed
`RateLimiterStrategyOptions?` and that type has to be resolvable to use the options at all. You
pay one small package reference; you do not get a rate limiter unless you configure one.

The core package has no `ILogger` dependency. It emits metrics and spans, and you log from a
strategy callback you write. `Resilion.Extensions` also offers `TelemetryOptions.AddLogging(ILogger)`,
which logs every telemetry event at its severity. See [telemetry.md](telemetry.md#enrichment-listeners-and-severity).

---

## Quick setup

### Console app / library (no DI)

```csharp
using Resilion;

var pipeline = Pipeline.Create(b => b
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddTimeout(TimeSpan.FromSeconds(10)));

var result = await pipeline.ExecuteAsync(
    static (client, ct) => client.GetStringAsync("https://api.example.com", ct),
    httpClient);
```

### ASP.NET Core / DI

```csharp
using Resilion;
using Resilion.Extensions;

// In Program.cs or Startup:
services.AddResiliencePipeline("http-retry", b => b
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 })
    .AddTimeout(TimeSpan.FromSeconds(10)));

// In your service:
public class MyService(ResiliencePipelineRegistry<string> registry)
{
    private readonly Pipeline _pipeline = registry.GetPipeline("http-retry");

    public Task<string> GetDataAsync(CancellationToken ct)
        => _pipeline.ExecuteAsync(
            static (state, ct) => state.client.GetStringAsync(state.url, ct),
            (client: _httpClient, url: "https://api.example.com"),
            ct).AsTask();
}
```

### Pipelines whose configuration needs services

A registered pipeline is built lazily, on first use. If building it needs something from the
container — a logger for `OnRetry`, options, a shared `RateLimiter` — register it with the
overload whose factory takes an `IServiceProvider`:

```csharp
services.ConfigureResiliencePipelineRegistry(registry =>
    registry.RegisterPipeline("http-retry", (b, sp) => b
        .AddRetry(new RetryStrategyOptions
        {
            MaxRetryAttempts = 3,
            OnRetry = e =>
            {
                sp.GetRequiredService<ILogger<MyService>>().LogWarning(e.Exception, "Retry {N}", e.AttemptNumber);
                return default;
            },
        })));
```

That provider is the **root** one, because the registry is a singleton: resolve singletons only —
a scoped service resolved there would be captured by a pipeline that outlives every scope. A
registry created with `new ResiliencePipelineRegistry<string>()` has no provider, so these
overloads throw `InvalidOperationException` at registration on it.

### With rate limiting

```xml
<ItemGroup>
    <PackageReference Include="Resilion" Version="0.1.0" />
    <PackageReference Include="Resilion.RateLimiting" Version="0.1.0" />
</ItemGroup>
```

```csharp
using Resilion;
using Resilion.RateLimiting;
using System.Threading.RateLimiting;

var limiter = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
{
    PermitLimit = 10,
    QueueLimit = 0,
});

var pipeline = Pipeline.Create(b => b
    .AddRateLimiter(new RateLimiterStrategyOptions { RateLimiter = limiter })
    .AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 3 }));
```

---

## Supported .NET versions

- .NET 8.0+

## License

[Apache-2.0](../LICENSE)
