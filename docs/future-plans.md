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

| # | Item | Priority | Type | Target | Effort | Status |
|---|------|----------|------|--------|--------|--------|
| 45 | Telemetry enrichment (MeteringEnricher, listeners) | P2 | Feature | unscheduled | Medium | Open |
| 5 | CancellationTokenSource pooling for Timeout | P2 | Improvement | unscheduled | Medium | Open |
| 47 | CI code coverage collection | P3 | Infrastructure | unscheduled | Medium | **Blocked** |

---

## P0 — Must land before 1.0.0

_Empty._ Everything that was blocking 1.0.0 has shipped — see `## Retired items` and
[CHANGELOG.md](../CHANGELOG.md). A new entry belongs here only if it makes something the library
already claims untrue, or produces a silently wrong answer.

## P1 — Next (post-1.0)

## P2 — Backlog

### 45. Telemetry Enrichment

**Status:** Open
**Type:** Feature
**Target:** unscheduled
**Depends on:** #56 (span coverage must be complete first)
**Verified:** 2026-11-30 — `grep -n 'static readonly' src/Resilion/Telemetry/ResilionTelemetry.cs`
→ `Meter`, `ActivitySource` and all seven counters are static; no per-pipeline hook exists.
`grep -rn 'ResilionTelemetry\.[A-Za-z]*\.Add(' src --include='*.cs'` → **12 emit sites in 7 files**
(retry 1, circuit breaker 2, timeout 2, fallback 2, hedging 2, rate limiter 2, chaos 1) — fewer
than this entry once implied, since #27 merged the four retry loops into one.

**Why**

Polly supports `MeteringEnricher` (custom tags on all telemetry events), `TelemetryListeners` (raw
event listeners), and `SeverityProvider` (adjust/suppress severity). Resilion's telemetry is static
counters only.

**Design**

Enrichment needs per-pipeline state, but the `Meter` and `ActivitySource` are static. The channel
already exists: **`ResilienceContext`**, which every execute entry point already stamps with
`PipelineName`. Add `internal ResilionTelemetryOptions? Telemetry` to the context (cleared in
`Reset()`), a `public ResilionTelemetryOptions? TelemetryOptions` on `PipelineBuilderBase`, and thread
it through `Build()` into the `Pipeline` constructor — **including the two
`Name is not null ? … : Pipeline.Empty` early-return branches**, which otherwise silently drop the
options for empty pipelines.

Then replace every `counter.Add(…)` with an `internal static TelemetryEmitter.Emit(instrument, in resilienceEvent, context)`
that resolves severity, returns early on `None` (suppression), emits, and invokes listeners.

**Preserving the zero-cost path is mandatory.** When `context.Telemetry` is null or carries no
enrichers, `Emit` must use the existing two-tag `counter.Add(1, tag1, tag2)` overload —
byte-for-byte the current behaviour. Only with enrichers present does it build a `TagList` (a struct
with inline storage for 8 tags, so even the enriched path stays allocation-free for typical tag
counts). [telemetry.md](telemetry.md)'s "zero-cost when unused" claim must remain true, and a
benchmark should prove it.

**The plumbing goes in core, not `Resilion.Extensions`** (an earlier draft of this entry said
otherwise). The emit sites are in core and core cannot depend on Extensions. Extensions adds only the
`ILogger` bridge, which means re-adding the `Microsoft.Extensions.Logging.Abstractions` reference
to `Resilion.Extensions`. It was removed before 1.0 rather than shipped dead: it had no
references in any source file, so it made consumers restore a package for nothing and implied a
logging integration that did not exist.

**Be honest about severity:** core has no logger, so severity is only meaningful for suppression via
`None` and for user listeners. Say that rather than implying log-level integration.

**Hard prerequisite:** ship #56 first. Enrichment layered on top of partial span coverage gives users
enrichment that silently doesn't apply on typed pipelines — worse than no enrichment.

**Effort:** Medium. Twelve emit sites in seven files, one new emitter, options plumbing through the
builder and context, and the zero-cost benchmark. The context already carries per-execution
library state the same way (`ChainTerminal`, #4), so the plumbing has a precedent.

---

### 5. CancellationTokenSource Pooling for Timeout

**Status:** Open
**Type:** Improvement
**Target:** unscheduled
**Verified:** 2026-11-30 — `grep -n 'CreateLinkedTokenSource\|CreateTimer' src/Resilion/Timeout/TimeoutStrategy.cs`
→ CTS at `:35` (async) and `:136` (sync), timer at `:55` and `:156`; one of each per execution, on
both paths.

**Measured 2026-11-30 — the first half of the gate passes; the second needs a prototype.**
`TimeoutAllocationBenchmarks` (`--job medium`): a timeout-only pipeline allocates 392 B/op on the
happy path against 96 B empty; the CTS + `ITimer` pair alone is 168 B — **43%** of the pipeline's
bytes, over the 25% bar. Whether pooling can remove >= 20% (78 B) with no wall-clock cost is the
second half, and it needs a working prototype — see the hazard below before writing one.

**The hazard a prototype must solve.** A pooled `ITimer` is re-armed with `Change`, but `ITimer`
gives no way to wait for a callback already in flight. A late callback from one execution can
therefore fire after the pair is back in the pool and re-armed for the next — cancelling the next
caller's token, a spurious `TimeoutRejectedException`. The callback's state is fixed at timer
creation, so it cannot carry a generation, and an armed/fired flag alone has an ABA problem.
`CancelAfter` would sidestep it but breaks `FakeTimeProvider`, which is a hard no.

**Why**

The Timeout strategy allocates one `CancellationTokenSource` per execution.
`CancellationTokenSource.TryReset()` (since .NET 6) enables pooling — reset and reuse instead of
allocating.

**What is still unmeasured**

`TimeoutAllocationBenchmarks` covers the happy path, the firing path and the CTS + `ITimer` pair
alone (numbers above). What it cannot measure is the saving itself: bytes/op and wall-clock with a
pooled pair, on both paths — the firing path being where `TryReset()` returns `false` and pooling
yields nothing. That needs the prototype.

**Decision rule:** implement pooling only if the CTS + `ITimer` pair is **> 25%** of total bytes/op for
a timeout-only pipeline **and** pooling removes **>= 20%** of bytes/op with no wall-clock regression.

**The ceiling is lower than this issue implies.** `_timeProvider.CreateTimer(…)` also allocates an
`ITimer` per execution, so pooling only the CTS caps the upside at roughly half. The larger lever —
`CancellationTokenSource.CancelAfter`, which rides the shared timer queue instead of allocating —
**breaks `FakeTimeProvider` testability**, and `builder.TimeProvider` is the repo's single
time-injection seam. That is a hard no. So if this is done at all it must pool the **pair** behind one
policy, which is materially more complex than a "Medium" estimate and carries the `TryReset()`
timer-state edge cases noted below.

Note that #46 *adds* one small allocation to this path, so re-baseline before measuring.

**Complexity:** Medium-to-high. `TryReset()` has edge cases around timer state and concurrent
cancellation.

**Effort:** Medium.

---

## P3 — Low priority / blocked

### 47. CI Code Coverage Collection

**Status:** Blocked
**Type:** Infrastructure
**Target:** unscheduled
**Verified:** 2026-11-30 — `grep -rn 'coverlet\|CodeCoverage' --include='*.props' --include='*.csproj' --include='*.yml' .`
→ no hits. No coverage tooling is referenced anywhere; `coverlet.collector` was removed in
`0595583` (CHANGELOG `[1.0.0]`).

**Why**

The test projects target `Microsoft.Testing.Platform` (MTP) via `xunit.v3`, not classic VSTest.
`coverlet.collector`, which the test projects used to reference, is a VSTest data
collector, so `dotnet test --collect:"XPlat Code Coverage"` is silently ignored under MTP: verified
locally, it produces zero output and no error. The MTP-native replacement,
`Microsoft.Testing.Extensions.CodeCoverage`, does work in isolation
(`dotnet test <project> -- --coverage --coverage-output-format cobertura` produces a real
`.cobertura.xml`) — but adding it as a shared package reference in `tests/Directory.Build.props` broke
`dotnet build`/`dotnet restore` entirely on this machine's installed SDK (10.0.100, resolved via
`global.json`'s `rollForward: latestMajor`) with
`NETSDK1013: The TargetFramework value '' was not recognized` — **reproduced twice**, and confirmed the
package is the cause by reverting it and rebuilding successfully. This looks like a version
incompatibility between `Microsoft.Testing.Extensions.CodeCoverage` 17.14.2 and the newest installed
SDK, not a problem with the approach.

**Fix — try the tool-based route first; it has no project-file blast radius at all:**

```bash
dotnet tool install -g dotnet-coverage
dotnet-coverage collect --output-format cobertura --output coverage.cobertura.xml "dotnet test -c Release"
```

`dotnet-coverage` attaches to the test host process and is agnostic to VSTest vs MTP. If this produces
a non-empty report, this item is solved without touching a single project file.

**If the package route is still needed, test it in isolation:**

1. Throwaway branch, never merged as-is.
2. **Do not edit `tests/Directory.Build.props`.** Add the reference to exactly one project file, so a
   bad version cannot break the other project's restore. **This is the specific mistake that produced
   the previous failure.**
3. `dotnet package search Microsoft.Testing.Extensions.CodeCoverage --take 20`. **Pin an exact
   version**; never a floating range.
4. **Remove the SDK variable from the experiment.** Test each supported SDK explicitly, without
   editing the shared `global.json` — run with `DOTNET_ROLL_FORWARD=disable` against an explicitly
   installed 8.0.404, then 9.0.x, then the newest installed, confirming `dotnet --version` each time.
5. **Success criteria, all four, on all three SDKs:** restore succeeds; `dotnet build -c Release`
   succeeds; the coverage run emits a `.cobertura.xml` with **`line-rate > 0`** — not merely a
   non-empty file, since the coverlet no-op produced no error either; and a whole-solution build still
   succeeds.
6. Only then move the reference into `tests/Directory.Build.props` and add a `coverage` job to
   `test.yml` uploading the report as an artifact. **No badge until a published report exists** — a
   badge without a live report behind it is an unverified claim.
7. **If it fails again**, append the exact version, SDK and error here rather than leaving a generic
   "blocked", so the next attempt doesn't repeat a known-bad combination.

**Note:** the `NETSDK1013` failure above was recorded against SDK 10.0.100 and package 17.14.2. Both
have probably moved since, so re-check before assuming it still reproduces.

**Effort:** Medium, mostly experimentation.

---

## Retired items

Numbers that have left the active list. **Never reuse a number.**

| # | Title | Disposition |
|---|-------|-------------|
| 49 | Telemetry counters carry no dimensions/tags | Implemented — see CHANGELOG `[1.0.0-pre]`. Residual gap filed as #55. |
| 50 | ActivitySource declared but never used | Partially implemented — untyped async+sync paths only, see CHANGELOG `[1.0.0-pre]`. Residual gap filed as #56. |
| 51 | No public API surface tracking | Package wired up only; the files were not in analyzer format and nothing enforced the rules. See CHANGELOG `[1.0.0-pre]`. Actual enforcement filed as #57. |
| 46 | Timeout cancellation TOCTOU race | Fixed — atomic first-cause recording. See CHANGELOG `[Unreleased]`. |
| 52 | No SourceLink, symbol packages, or deterministic builds | Done — SourceLink, .snupkg and deterministic CI builds. See CHANGELOG `[Unreleased]`. |
| 53 | No SECURITY.md | Done — `SECURITY.md` added. Requires Private Vulnerability Reporting to stay enabled. |
| 55 | Hedging sync path never increments hedging.attempts | Fixed. See CHANGELOG `[Unreleased]`. |
| 56 | Typed strategies emit no ActivitySource spans | Fixed — spans extracted to `StrategyActivity` and applied to all entry points. |
| 57 | PublicAPI files not in analyzer format; no CI enforcement | Fixed — files regenerated, RS0016/RS0017 are errors in CI. |
| 58 | telemetry.md documents span tags that don't exist | Fixed — documented tag set now matches the code. |
| 59 | Hedging drops PipelineName on per-attempt contexts | Fixed. See CHANGELOG `[Unreleased]`. |
| 60 | Typed-strategy result mismatch silently skips the strategy | Fixed — now throws `InvalidOperationException`. |
| 44 | `IConfiguration` binding for strategy options | Done — five bindable DTOs in `Resilion.Extensions.Configuration`. See CHANGELOG `[Unreleased]` and [configuration.md](configuration.md). |
| 40 | `Resilion.Chaos` — chaos engineering | Done — fault, outcome, latency and behavior injection, plus a not-innermost ordering warning. See CHANGELOG `[Unreleased]` and [chaos.md](chaos.md). |
| 62 | Event handler properties reject a bare lambda | Fixed — `ResilienceEventHandler<TArgs>` is now a delegate returning `ValueTask`, so lambdas and method groups convert. See CHANGELOG `[Unreleased]`. |
| 30 | FallbackAction/ResilienceEventHandler `Task.Run` missing token | Half closed by #62, which removed the `ResilienceEventHandler` call site entirely. Remainder filed as #70. |
| 61 | README's synchronous-execution claims are broader than the truth | Fixed — claim scoped, four exceptions documented. |
| 39 | Resilion.Http — HttpClient integration | Implemented. See CHANGELOG `[Unreleased]`. Residual gaps filed as #63–#66. |
| 10 | Resilion.Testing package | Deferred; the two core gaps behind it (`CircuitBreakerStateProvider`, public `Pipeline.Name`) shipped instead. See CHANGELOG `[Unreleased]`. |
| 12 | Hedging: HedgingDelayGenerator | Implemented. See CHANGELOG `[Unreleased]`. |
| 41 | Pipeline dynamic reload via IOptionsMonitor | Implemented. See CHANGELOG `[Unreleased]`. |
| 42 | Keyed services support | Implemented — always on, with idempotent `Pipeline.Dispose` as its prerequisite. |
| 43 | PredicateBuilder<T> fluent API | Implemented — generic and non-generic. See CHANGELOG `[Unreleased]`. |
| 70 | FallbackAction `Task.Run` missing CancellationToken | Fixed differently — async fallback factories and event handlers now share one internal `SyncOverAsync` helper, so the sync path runs the factory inline with the `SynchronizationContext` cleared instead of always hopping to the pool. The token is deliberately not passed on the remaining non-default-`TaskScheduler` branch: the async path never checks it either. See CHANGELOG `[Unreleased]`. |
| 27 | Retry typed/untyped strategy duplication (4 loops) | Fixed — one internal `RetryLoop` (async + sync), parameterized by a struct `IRetryPolicy<TResult>` so the JIT specializes it and nothing new is allocated. Benchmarked before/after in `benchmarks/results/README.md` § Retry loops: allocations identical; up to +8 ns on a happy path and roughly +15 ns per retry. See CHANGELOG `[Unreleased]`. |
| 63 | Outcome-aware retry delay (blocks Retry-After) | Implemented as `DelayGenerator` on both retry options, not as an outcome on `RetryDelay.Custom`'s context: `RetryDelay` is non-generic and shared by typed and untyped options, so a typed variant could only be checked at run time. `Resilion.Http` honours `Retry-After` by default via `HttpRetryAfter`. See CHANGELOG `[Unreleased]`. |
| 65 | Registry factory with IServiceProvider | Implemented — two `RegisterPipeline` overloads taking `Action<…, IServiceProvider>`, throwing at registration on a provider-less registry. Doing it deleted `Resilion.Http`'s `RootProviderAccessor`, which the entry called "deterministic" — it was not: resolving a pipeline before any client existed threw (and #67 then cached that), and the accessor was shared across containers built from one collection. See CHANGELOG `[Unreleased]`. |
| 67 | Registry caches a failed pipeline build until invalidated | Fixed with the entry's option (1) plus backoff, but keeping the entry rather than removing it: the failure is stored in it and rethrown for one second, then the factory re-runs. Keeping the entry is what makes the window work and keeps `InvalidatePipeline` returning `true` for a remembered failure. See CHANGELOG `[Unreleased]` and [dynamic-reload.md](dynamic-reload.md#consistency). |
| 68 | Chaos strategy options not bindable from IConfiguration | Implemented — four DTOs in `Resilion.Chaos.Configuration` (not `Resilion.Extensions`, which does not reference chaos). `Enabled` deliberately not bindable; `InjectionRate: 0` is the off-switch. The entry's claim that only the behaviour options "cannot be usefully bound" was wrong — fault and outcome need their payload in code too — so all four got a DTO for the rate. See CHANGELOG `[Unreleased]` and [chaos.md](chaos.md#injection-rates-from-configuration). |
| 66 | Synchronous ExecuteOutcome | Implemented — `ExecuteOutcome` on `Pipeline` and `Pipeline<T>`, and with it synchronous `HttpClient.Send` in `Resilion.Http`. The standard hedging handler refuses `Send` outside sequential mode rather than degrading. See CHANGELOG `[Unreleased]`. |
| 69 | No chaos injection on the standard HTTP handler | Done with option (3): `AddStandardResilienceStrategies` / `AddStandardHedgingStrategies` on `PipelineBuilder<HttpResponseMessage>`, and the standard handlers now call them, so there is one implementation. No `Resilion.Chaos` dependency. Residual difference (late disposal on `AddResilienceHandler`) filed as #73. See CHANGELOG `[Unreleased]`. |
| 71 | `AddResiliencePipeline<TOptions>` emits IL2091 under Native AOT | Fixed in 1.0.0 (`e486310`) — `DynamicallyAccessedMembers` on both configurators and the four public overloads. Re-verified 2026-11-30: AOT publish of the samples emits no IL warnings. See CHANGELOG `[1.0.0]`. |
| 4 | Per-call delegate allocation in pipeline chain | Fixed, chosen deliberately after the decision benchmark showed Resilion already allocating less than Polly under latency (2 of 3 triggers fired against the bare baseline). The chain is pre-composed: components cache their "next" delegate and read the terminal from an internal context slot, written only by entry points. Custom strategies, `AddPipeline` segments and same-context nested executions keep the closure path. Measured: HTTP handler 2,240 to 1,832 B/call, typed retry 192 to 96 B; one regression, an untyped four-strategy pipeline ~4% slower, recorded in benchmarks/results. See CHANGELOG `[Unreleased]` and [tradeoffs.md](tradeoffs.md). |
| 9 | Synchronous delays bypass TimeProvider (untestable) | Fixed — one internal `SyncDelay.Wait`: the system clock keeps the allocation-free `WaitHandle` path, any other provider gets a timer created from it and a `ManualResetEventSlim`. Retry and chaos latency both use it. See CHANGELOG `[Unreleased]`. |
| 54 | Evaluate multi-targeting net9.0 for System.Threading.Lock | **Evaluated and rejected.** Failed its pre-agreed gate on both counts: no contended win (+2% slower at 16 threads, a within-noise 2% faster at 64, against a required >= 5%), and 3% slower at 4 threads with non-overlapping intervals, a veto on its own. Its only win is uncontended (12% at 1 thread). Numbers: [benchmarks/results/README.md](../benchmarks/results/README.md#lock-primitive-future-plans-54--rejected). |
| 11 | Hedging: O(N²) WhenAny continuation registration | **Closed with #54.** `Task.WhenEach` is net9.0-only, #54 rejected net9.0 multi-targeting, and the entry had already ruled out a hand-rolled net8 equivalent as more allocation at the N hedging runs at. N is a small user-chosen constant; the bounded cost stands. |
| 48 | Benchmark CI on PRs | Done — `.github/workflows/benchmarks.yml`: base and head benchmarked back to back on one runner, flagged by the entry's thresholds, manual dispatch + nightly, job summary only, never fails the build. Comparison verified locally against real BenchmarkDotNet JSON; the `pull_request` trigger and sticky comment wait until it has run stably. |
| 73 | AddResilienceHandler disposes discarded responses late | Fixed with option (2), as public API: `Pipeline.MayRunAttemptsConcurrently`, declared per built-in strategy and conservative for custom ones. `Resilion.Http` asks the built pipeline instead of assuming per handler kind. See CHANGELOG `[Unreleased]`. |
| 64 | Synchronous handler invocation is internal | Done — `ResilienceEventHandlerExtensions` and `InvokeSync` made public, with a null check, and documented in [custom-strategies.md](custom-strategies.md#invoking-a-users-callback). See CHANGELOG `[Unreleased]`. |
| 72 | FallbackAction rejects a bare lambda (CS1660) | Fixed with the entry's option (1): `FallbackAction<T>.From` and `FromAsync`, separate names so `async` lambdas are never ambiguous. Additive; option (2), making it a delegate, stays a 2.0 question. See CHANGELOG `[Unreleased]`. |

---

See also: [tradeoffs.md](tradeoffs.md) — accepted design imperfections with reasoning for why they
won't be fixed, and [verification.md](verification.md) — the commands that back every factual claim in
this file.
