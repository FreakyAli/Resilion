# Future Plans

Features, improvements, and known tradeoffs still open for future versions of Resilion. This
is a todo list, not a changelog — once something here is implemented, it comes out of this file
in the same PR (see [CONTRIBUTING.md](../CONTRIBUTING.md) § Future-plans hygiene for the rule, and
[CHANGELOG.md](../CHANGELOG.md) for what's already shipped). Each entry includes enough detail to
serve as a starting point for implementation.

## Type Classification

| Type | Meaning | Impact | Examples |
|------|---------|--------|----------|
| **Feature** | New capability that extends Resilion's functionality beyond current scope | Additive — users gain new resilience options or integrations | Rate Limiter, Hedging, DI integration, Telemetry |
| **Fix** | Correctness issue, performance bug, or missing validation in existing features | Blocking/Correctness — existing code may behave incorrectly or sub-optimally | Timeout cancellation race, missing telemetry increments |
| **Documentation** | Gaps in docs, missing behavioral explanations, or unclear semantics | Clarity — improves developer experience and correctness of usage | Strategy ordering guide, cancellation semantics |
| **Improvement** | Enhancement to an existing feature that doesn't change its API contract | Quality — existing code works but could work better | Retry loop deduplication, CTS pooling |
| **Infrastructure** | CI/CD, packaging, tooling, or repository quality improvements | Adoption — removes friction for users and contributors | Benchmarks, SourceLink, public API enforcement |

**How to read this file**

- **Every entry carries front-matter** stating its `Status`, `Type`, `Target` release, and the date
  and command last used to **verify** its factual claims. `Status: Complete` is not a legal value —
  a completed item leaves this file.
- **`Target` answers "is this a release blocker?"**; `Priority` answers "how much does it matter?".
  Conflating the two is what let three already-implemented items sit in this file as open work.
- **Fixes** are prioritized over Features when they affect correctness.
- **Documentation** accompanies every Feature — document what it does and why.
- **No claim about current behaviour is written from memory.** Re-run the command from
  [verification.md](verification.md) and record it in the entry's `Verified` field.

## Priority Matrix

Generated from the entries below. A row here without a `### <n>.` entry below — or an
entry without a row here — is a bug in this file; see CONTRIBUTING.md § Future-plans hygiene.

_Empty._ Every filed item has shipped or been retired; see `## Retired items`.

---

## P0 — Must land before 1.0.0

_Empty._ Everything that was blocking 1.0.0 has shipped — see `## Retired items` and
[CHANGELOG.md](../CHANGELOG.md). A new entry belongs here only if it makes something the library
already claims untrue, or produces a silently wrong answer.

## P1 — Next (post-1.0)

_Empty._

## P2 — Backlog

_Empty._

## P3 — Low priority / blocked

_Empty._

---

## Retired items

Numbers that have left the active list. **Never reuse a number.**

| # | Title | Disposition |
|---|-------|-------------|
| 49 | Telemetry counters carry no dimensions/tags | Implemented — see CHANGELOG `[1.0.0-pre]`. Residual gap filed as #55. |
| 50 | ActivitySource declared but never used | Partially implemented — untyped async+sync paths only, see CHANGELOG `[1.0.0-pre]`. Residual gap filed as #56. |
| 51 | No public API surface tracking | Package wired up only; the files were not in analyzer format and nothing enforced the rules. See CHANGELOG `[1.0.0-pre]`. Actual enforcement filed as #57. |
| 46 | Timeout cancellation TOCTOU race | Fixed — atomic first-cause recording. See CHANGELOG `[1.0.0]`. |
| 52 | No SourceLink, symbol packages, or deterministic builds | Done — SourceLink, .snupkg and deterministic CI builds. See CHANGELOG `[1.0.0]`. |
| 53 | No SECURITY.md | Done — `SECURITY.md` added. Requires Private Vulnerability Reporting to stay enabled. |
| 55 | Hedging sync path never increments hedging.attempts | Fixed. See CHANGELOG `[1.0.0]`. |
| 56 | Typed strategies emit no ActivitySource spans | Fixed — spans extracted to `StrategyActivity` and applied to all entry points. |
| 57 | PublicAPI files not in analyzer format; no CI enforcement | Fixed — files regenerated, RS0016/RS0017 are errors in CI. |
| 58 | telemetry.md documents span tags that don't exist | Fixed — documented tag set now matches the code. |
| 59 | Hedging drops PipelineName on per-attempt contexts | Fixed. See CHANGELOG `[1.0.0]`. |
| 60 | Typed-strategy result mismatch silently skips the strategy | Fixed — now throws `InvalidOperationException`. |
| 44 | `IConfiguration` binding for strategy options | Done — five bindable DTOs in `Resilion.Extensions.Configuration`. See CHANGELOG `[1.0.0]` and [configuration.md](configuration.md). |
| 40 | `Resilion.Chaos` — chaos engineering | Done — fault, outcome, latency and behavior injection, plus a not-innermost ordering warning. See CHANGELOG `[1.0.0]` and [chaos.md](chaos.md). |
| 62 | Event handler properties reject a bare lambda | Fixed — `ResilienceEventHandler<TArgs>` is now a delegate returning `ValueTask`, so lambdas and method groups convert. See CHANGELOG `[1.0.0]`. |
| 30 | FallbackAction/ResilienceEventHandler `Task.Run` missing token | Half closed by #62, which removed the `ResilienceEventHandler` call site entirely. Remainder filed as #70. |
| 61 | README's synchronous-execution claims are broader than the truth | Fixed — claim scoped, four exceptions documented. |
| 39 | Resilion.Http — HttpClient integration | Implemented. See CHANGELOG `[1.0.0]`. Residual gaps filed as #63–#66. |
| 10 | Resilion.Testing package | Deferred; the two core gaps behind it (`CircuitBreakerStateProvider`, public `Pipeline.Name`) shipped instead. See CHANGELOG `[1.0.0]`. |
| 12 | Hedging: HedgingDelayGenerator | Implemented. See CHANGELOG `[1.0.0]`. |
| 41 | Pipeline dynamic reload via IOptionsMonitor | Implemented. See CHANGELOG `[1.0.0]`. |
| 42 | Keyed services support | Implemented — always on, with idempotent `Pipeline.Dispose` as its prerequisite. |
| 43 | PredicateBuilder<T> fluent API | Implemented — generic and non-generic. See CHANGELOG `[1.0.0]`. |
| 70 | FallbackAction `Task.Run` missing CancellationToken | Fixed differently — async fallback factories and event handlers now share one internal `SyncOverAsync` helper, so the sync path runs the factory inline with the `SynchronizationContext` cleared instead of always hopping to the pool. The token is deliberately not passed on the remaining non-default-`TaskScheduler` branch: the async path never checks it either. See CHANGELOG `[1.0.1]`. |
| 27 | Retry typed/untyped strategy duplication (4 loops) | Fixed — one internal `RetryLoop` (async + sync), parameterized by a struct `IRetryPolicy<TResult>` so the JIT specializes it and nothing new is allocated. Benchmarked before/after in `benchmarks/results/README.md` § Retry loops: allocations identical; up to +8 ns on a happy path and roughly +15 ns per retry. See CHANGELOG `[1.0.1]`. |
| 63 | Outcome-aware retry delay (blocks Retry-After) | Implemented as `DelayGenerator` on both retry options, not as an outcome on `RetryDelay.Custom`'s context: `RetryDelay` is non-generic and shared by typed and untyped options, so a typed variant could only be checked at run time. `Resilion.Http` honours `Retry-After` by default via `HttpRetryAfter`. See CHANGELOG `[1.0.1]`. |
| 65 | Registry factory with IServiceProvider | Implemented — two `RegisterPipeline` overloads taking `Action<…, IServiceProvider>`, throwing at registration on a provider-less registry. Doing it deleted `Resilion.Http`'s `RootProviderAccessor`, which the entry called "deterministic" — it was not: resolving a pipeline before any client existed threw (and #67 then cached that), and the accessor was shared across containers built from one collection. See CHANGELOG `[1.0.1]`. |
| 67 | Registry caches a failed pipeline build until invalidated | Fixed with the entry's option (1) plus backoff, but keeping the entry rather than removing it: the failure is stored in it and rethrown for one second, then the factory re-runs. Keeping the entry is what makes the window work and keeps `InvalidatePipeline` returning `true` for a remembered failure. See CHANGELOG `[1.0.1]` and [dynamic-reload.md](dynamic-reload.md#consistency). |
| 68 | Chaos strategy options not bindable from IConfiguration | Implemented — four DTOs in `Resilion.Chaos.Configuration` (not `Resilion.Extensions`, which does not reference chaos). `Enabled` deliberately not bindable; `InjectionRate: 0` is the off-switch. The entry's claim that only the behaviour options "cannot be usefully bound" was wrong — fault and outcome need their payload in code too — so all four got a DTO for the rate. See CHANGELOG `[1.0.1]` and [chaos.md](chaos.md#injection-rates-from-configuration). |
| 66 | Synchronous ExecuteOutcome | Implemented — `ExecuteOutcome` on `Pipeline` and `Pipeline<T>`, and with it synchronous `HttpClient.Send` in `Resilion.Http`. The standard hedging handler refuses `Send` outside sequential mode rather than degrading. See CHANGELOG `[1.0.1]`. |
| 69 | No chaos injection on the standard HTTP handler | Done with option (3): `AddStandardResilienceStrategies` / `AddStandardHedgingStrategies` on `PipelineBuilder<HttpResponseMessage>`, and the standard handlers now call them, so there is one implementation. No `Resilion.Chaos` dependency. Residual difference (late disposal on `AddResilienceHandler`) filed as #73. See CHANGELOG `[1.0.1]`. |
| 71 | `AddResiliencePipeline<TOptions>` emits IL2091 under Native AOT | Fixed in 1.0.0 (`e486310`) — `DynamicallyAccessedMembers` on both configurators and the four public overloads. Re-verified 2026-11-30: AOT publish of the samples emits no IL warnings. See CHANGELOG `[1.0.0]`. |
| 4 | Per-call delegate allocation in pipeline chain | Fixed, chosen deliberately after the decision benchmark showed Resilion already allocating less than Polly under latency (2 of 3 triggers fired against the bare baseline). The chain is pre-composed: components cache their "next" delegate and read the terminal from an internal context slot, written only by entry points. Custom strategies, `AddPipeline` segments and same-context nested executions keep the closure path. Measured: HTTP handler 2,240 to 1,832 B/call, typed retry 192 to 96 B; one regression, an untyped four-strategy pipeline ~4% slower, recorded in benchmarks/results. See CHANGELOG `[1.0.1]` and [tradeoffs.md](tradeoffs.md). |
| 9 | Synchronous delays bypass TimeProvider (untestable) | Fixed — one internal `SyncDelay.Wait`: the system clock keeps the allocation-free `WaitHandle` path, any other provider gets a timer created from it and a `ManualResetEventSlim`. Retry and chaos latency both use it. See CHANGELOG `[1.0.1]`. |
| 54 | Evaluate multi-targeting net9.0 for System.Threading.Lock | **Evaluated and rejected.** Failed its pre-agreed gate on both counts: no contended win (+2% slower at 16 threads, a within-noise 2% faster at 64, against a required >= 5%), and 3% slower at 4 threads with non-overlapping intervals, a veto on its own. Its only win is uncontended (12% at 1 thread). Numbers: [benchmarks/results/README.md](../benchmarks/results/README.md#lock-primitive-future-plans-54--rejected). |
| 11 | Hedging: O(N²) WhenAny continuation registration | **Closed with #54.** `Task.WhenEach` is net9.0-only, #54 rejected net9.0 multi-targeting, and the entry had already ruled out a hand-rolled net8 equivalent as more allocation at the N hedging runs at. N is a small user-chosen constant; the bounded cost stands. |
| 48 | Benchmark CI on PRs | Done — `.github/workflows/benchmarks.yml`: base and head benchmarked back to back on one runner, flagged by the entry's thresholds, manual dispatch + nightly, job summary only, never fails the build. Comparison verified locally against real BenchmarkDotNet JSON; the `pull_request` trigger and sticky comment wait until it has run stably. |
| 73 | AddResilienceHandler disposes discarded responses late | Fixed with option (2), as public API: `Pipeline.MayRunAttemptsConcurrently`, declared per built-in strategy and conservative for custom ones. `Resilion.Http` asks the built pipeline instead of assuming per handler kind. See CHANGELOG `[1.0.1]`. |
| 64 | Synchronous handler invocation is internal | Done — `ResilienceEventHandlerExtensions` and `InvokeSync` made public, with a null check, and documented in [custom-strategies.md](custom-strategies.md#invoking-a-users-callback). See CHANGELOG `[1.0.1]`. |
| 72 | FallbackAction rejects a bare lambda (CS1660) | Fixed with the entry's option (1): `FallbackAction<T>.From` and `FromAsync`, separate names so `async` lambdas are never ambiguous. Additive; option (2), making it a delegate, stays a 2.0 question. See CHANGELOG `[1.0.1]`. |
| 45 | Telemetry enrichment (MeteringEnricher, listeners) | Implemented — `PipelineBuilderBase.TelemetryOptions` with enrichers, listeners and a severity provider, plumbed through the context as the entry designed. No-options path unchanged: identical bytes/op on `RetryLoopBenchmarks`. `EventName`, `Severity`, `PipelineName` and `OperationKey` are copied into `ResilienceTelemetryEvent`, so those stay valid on a stored event; its `Context` is pooled and is valid only inside the callback. `ILogger` bridge in `Resilion.Extensions`. See CHANGELOG `[Unreleased]` and [telemetry.md](telemetry.md#enrichment-listeners-and-severity). |
| 75 | `IConfiguration` binding for the standard HTTP handlers' options | Implemented — `HttpStandardResilienceConfiguration` and `HttpStandardHedgingConfiguration` in `Resilion.Http.Configuration`, with `IConfigurationSection` overloads on both handlers. Deviated from the entry twice: the classes default to the HTTP values, not the strategy classes' generic ones, which would have silently reset the backoff and breaker on a partial section; and a second overload takes a `configure` delegate after the section, for predicates and a rate limiter. `Retry-After` and the transient predicate survive, both tested. See CHANGELOG `[Unreleased]` and [http.md](http.md#from-configuration). |
| 47 | CI code coverage collection | Done with the package route, not the tool: `dotnet-coverage` 18.12.0 ships x64 profilers only, so on Apple Silicon it wrote an empty report claiming `line-rate="1"` ("Profiler was not initialized"), native or under Rosetta. `Microsoft.Testing.Extensions.CodeCoverage` 17.14.2 in `tests/Directory.Build.props` restores, builds and reports on SDKs 8.0.404, 9.0.101, 10.0.100 and 11.0.101, each with a forced restore; 17.14.x is the line for MTP 1.x, 18.x needs MTP 2.5. The `NETSDK1013` failure recorded here was reproduced and explained on 2026-12-30: an XML comment containing `--` makes MSBuild drop `tests/Directory.Build.props` without a parse error, so `TargetFramework` is empty (now `NETSDK1241` on SDK 11). The props comment warns against it. `test.yml` gained a `coverage` job that merges the four reports and fails on an empty or zero report. 90.7% line, 87.7% branch locally. No badge until a published report exists. See CHANGELOG `[Unreleased]`. |
| 74 | Per-endpoint hedging routing (Resilion.Http) | Implemented as the entry designed — `HttpStandardHedgingOptions.RouteAttempt` and `HttpRoutingArgs`, applied to each attempt's clone — with one change: the router reaches the handler through an internal strategy in the pipeline rather than the handler's construction, so it also works when `AddStandardHedgingStrategies` is composed into `AddResilienceHandler`. The strategy declares itself non-overlapping, so sequential hedging keeps eager disposal. Ordered and weighted endpoint groups were not built. See CHANGELOG `[Unreleased]` and [http.md](http.md#routing-attempts-to-other-endpoints). |
| 5 | CancellationTokenSource pooling for Timeout | Implemented — the source and timer are pooled as a pair, the entry's "must pool the pair" condition. The hazard is solved by comparing, under a lock, the time since the *current* arming with its timeout: a late callback is early for the next arming and re-arms instead of cancelling. Gate passed against the unmodified code, back to back, `--job medium`: 320 B to 120 B, async 193 to 162 ns, sync 132 to 96 ns, all cores 264 to 255 ns; the firing path within noise. Two variants failed it first: disarming on completion (sync +53%) and one shared fast slot (+5% on all cores). Residual behaviour change recorded in [tradeoffs.md](tradeoffs.md#a-pooled-timeout-token-outlives-its-execution). See CHANGELOG `[Unreleased]` and [benchmarks/results](../benchmarks/results/README.md#timeout-allocation-future-plans-5). |

---

See also: [tradeoffs.md](tradeoffs.md) — accepted design imperfections with reasoning for why they
won't be fixed, and [verification.md](verification.md) — the commands that back every factual claim in
this file.
