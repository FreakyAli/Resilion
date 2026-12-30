# Telemetry

Resilion emits metrics via .NET's built-in `System.Diagnostics.Metrics`. Zero overhead when no listener is attached.

## Metrics

All metrics are on the `"Resilion"` meter.

| Metric | Type | Emitted when |
|--------|------|-------------|
| `resilion.retry.attempts` | Counter | Each retry attempt |
| `resilion.timeout.expirations` | Counter | Timeout fires |
| `resilion.circuit_breaker.state_changes` | Counter | Any state transition |
| `resilion.fallback.activations` | Counter | Fallback triggers |
| `resilion.hedging.attempts` | Counter | Hedged attempt launches |
| `resilion.rate_limiter.rejections` | Counter | Rate limit rejection |
| `resilion.chaos.injections` | Counter | Chaos strategy injects (`Resilion.Chaos`); also tagged `chaos.strategy` |

### Metric tags

Counters carry two tags, plus any that [enrichers](#enrichment-listeners-and-severity) add;
chaos injections also carry `chaos.strategy`. Which strategy emitted the measurement is identified
by the instrument name itself (`resilion.retry.attempts`, `resilion.timeout.expirations`, …), not
by a tag.

| Tag | Example | Notes |
|-----|---------|-------|
| `pipeline.name` | `"http-api"` | Name passed to `AddResiliencePipeline()` or the registry key. **Null** for unnamed pipelines. |
| `operation.key` | `"GET /users"` | Custom operation key from `ResilienceContext`. Null unless you set it |

Example: A `resilion.retry.attempts` counter for a named pipeline emits as:
```
resilion.retry.attempts{pipeline.name="http-api", operation.key="GET /users"} = 3
```

This allows dashboards and alerting rules to group by pipeline and operation.

Counters are emitted identically on the asynchronous and synchronous paths, and strategies nested
inside a hedging strategy carry the enclosing pipeline's name. Both are pinned by tests
(`HedgingAttempts_SyncAndAsyncAgreeOnCount`, `NestedStrategyInsideHedging_EmitsPipelineNameTag`),
because both were previously broken in ways that were invisible until someone read a dashboard.

## Enrichment, listeners and severity

Set `TelemetryOptions` on the builder to add tags to a pipeline's metrics, receive its events
directly, or change their severity:

```csharp
var tenantKey = new ResiliencePropertyKey<string>("tenant");

var telemetry = new ResilionTelemetryOptions
{
    // Optional: change or suppress an event. Returning None drops it entirely.
    SeverityProvider = e => e.EventName == "resilion.retry.attempts"
        ? ResilienceEventSeverity.Information
        : e.Severity,
};
telemetry.MeteringEnrichers.Add(c => c.AddTag("tenant", c.Event.Context.Properties.GetValue(tenantKey, "none")));
telemetry.TelemetryListeners.Add(e => Console.WriteLine($"{e.EventName} {e.Severity} {e.PipelineName}"));
telemetry.AddLogging(logger); // Resilion.Extensions: logs each event at its severity

var pipeline = Pipeline.Create(b =>
{
    b.Name = "http-api";
    b.TelemetryOptions = telemetry;
    b.AddRetry();
});
```

Default severities:

| Event | Severity |
|-------|----------|
| Retry, fallback, hedged attempt | `Warning` |
| Circuit opened or isolated | `Error` |
| Circuit half-open | `Warning` |
| Circuit closed | `Information` |
| Timeout, rate-limiter rejection | `Error` |
| Chaos injection | `Information` |

How it behaves:

- **Snapshotted at `Build()`.** Changing the options afterwards does not affect a built pipeline.
- **Applies to both paths and to every strategy in the pipeline**, including strategies nested
  inside hedging. It applies to metrics only, not to spans.
- **A pipeline composed with `AddPipeline` keeps its own options** for its own strategies; the
  strategies around it report with the outer pipeline's. Built without options, it reports with the
  outer pipeline's. Either way its events carry the outer pipeline's name.
- **A pipeline run inside another's callback with the same context**, through `ExecuteOutcome` or
  `ExecuteOutcomeAsync`, reports with its own name and options, and the outer pipeline's are
  restored when it returns.
- **`None` suppresses the event.** No metric is recorded and no listener runs.
- **Enrichers run only while something listens to the instrument.** Listeners always run.
- **Exceptions propagate.** Enrichers, listeners and the severity provider run inline when the event
  happens, and an exception from one reaches the caller, like one from an `OnRetry` handler.
- **Events can be stored**, except for `Context`, which is pooled: read it only inside the
  callback. `EventName`, `Severity`, `PipelineName` and `OperationKey` are copied into the event.
- **Up to eight tags in total record without allocating**, two of them the standard tags.
- Core has no logger, so severity only matters to listeners, such as `AddLogging`, and for
  suppression.

## ActivitySource spans

Resilion also emits OpenTelemetry `Activity` spans for distributed tracing, named after the strategy.

### Subscribing to ActivitySource

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource("Resilion"));
```

Or configure a global listener:

```csharp
var listener = new ActivityListener
{
    ShouldListenTo = source => source.Name == "Resilion",
    Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
};
ActivitySource.AddActivityListener(listener);
```

### Span names and tags

A span carries exactly four tags. These are the only keys the code sets — there is no `attempt`
tag and no `duration_ms` tag (use the span's own start/stop timestamps for duration).

```
Activity.OperationName = "Retry"  // or Timeout, Fallback, CircuitBreaker, RateLimiter, Hedging
Activity.Tags:
  - "strategy.name"  → "Retry"
  - "pipeline.name"  → "http-api"      // null for unnamed pipelines
  - "operation.key"  → "GET /users"    // null unless set on ResilienceContext
  - "outcome"        → "retry_exhausted"
```

`outcome` is set when the strategy finishes, and its vocabulary is strategy-specific:

| Value | Emitted by |
|-------|------------|
| `success` | every strategy, when the wrapped call succeeded |
| `failure` | every strategy, when the wrapped call returned a handled failure |
| `exception` | circuit breaker, when the call threw |
| `timeout` / `no_timeout` | timeout |
| `rejected` | circuit breaker (open circuit), rate limiter |
| `retry_exhausted` | retry, when all attempts were used |
| `fallback_applied` | fallback, when the fallback value was returned |
| `hedging_exhausted` | hedging, when no attempt succeeded |

## Subscribing

### dotnet-counters (CLI)

```bash
dotnet counters monitor --name <process-name> --counters Resilion
```

Or monitor by process ID:

```bash
dotnet counters monitor --process-id <pid> --counters Resilion
```

### OpenTelemetry

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter("Resilion"));
```

### Manual MeterListener

```csharp
var listener = new MeterListener();
listener.InstrumentPublished = (instrument, listener) =>
{
    if (instrument.Meter.Name == "Resilion")
        listener.EnableMeasurementEvents(instrument);
};
listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
    Console.WriteLine($"{instrument.Name}: {value}"));
listener.Start();
```

## Zero-cost when unused

After initialization, `Counter<long>.Add(1)` is a no-op at the runtime level when no `MeterListener` is subscribed. No allocation, no work during the metric recording path. Note: `ResilionTelemetry` eagerly allocates the `Meter`, `ActivitySource`, and measurement instruments at startup. Metrics only become active when something listens.

A pipeline without `TelemetryOptions`, or with all three left empty, makes exactly the same
two-tag `Add` call as before the options existed, with identical bytes/op on `RetryLoopBenchmarks`.

## Strategy callbacks vs metrics

Two complementary systems:

- **Callbacks** (`OnRetry`, `OnTimeout`, etc.) — inline, per-pipeline, for custom logic (logging, alerting, request mutation)
- **Metrics** — global, aggregated, for observability dashboards and alerting systems

Both fire on the same events. Use callbacks for per-request decisions. Use metrics for aggregate monitoring.
