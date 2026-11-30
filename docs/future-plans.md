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
| 4 | Per-call delegate allocation in pipeline chain | P1 | Improvement | post-1.0 | High | Open |
| 72 | FallbackAction rejects a bare lambda (CS1660) | P1 | Fix | post-1.0 | Low | Open |
| 9 | Synchronous delays bypass TimeProvider (untestable) | P1 | Fix | post-1.0 | Low | Open |
| 54 | Evaluate multi-targeting net9.0 for System.Threading.Lock | P1 | Improvement | post-1.0 | Medium | Open |
| 64 | Synchronous handler invocation is internal | P2 | Improvement | unscheduled | Low | Open |
| 45 | Telemetry enrichment (MeteringEnricher, listeners) | P2 | Feature | unscheduled | High | Open |
| 11 | Hedging: O(N²) WhenAny continuation registration (needs #54) | P2 | Improvement | unscheduled | Medium | Open |
| 5 | CancellationTokenSource pooling for Timeout | P2 | Improvement | unscheduled | Medium | Open |
| 66 | Synchronous ExecuteOutcome | P3 | Feature | unscheduled | Medium | Open |
| 69 | No chaos injection on the standard HTTP handler | P3 | Feature | unscheduled | Medium | Open |
| 48 | Benchmark CI on PRs | P3 | Infrastructure | unscheduled | Low | Open |
| 47 | CI code coverage collection | P3 | Infrastructure | unscheduled | Medium | **Blocked** |

---

## P0 — Must land before 1.0.0

_Empty._ Everything that was blocking 1.0.0 has shipped — see `## Retired items` and
[CHANGELOG.md](../CHANGELOG.md). A new entry belongs here only if it makes something the library
already claims untrue, or produces a silently wrong answer.

## P1 — Next (post-1.0)

### 72. `FallbackAction` Rejects a Bare Lambda

**Status:** Open
**Type:** Fix
**Target:** post-1.0
**Verified:** 2026-11-30 — a scratch project referencing `src/Resilion` assigning
`FallbackAction = ctx => "x"`, `= (context) => "x"` and `= async ctx => { await Task.Yield(); return "x"; }`
to a `FallbackStrategyOptions<string>` → `CS1660: Cannot convert lambda expression to type
'FallbackAction<string>' because it is not a delegate type`, all three.

**Why**

This is #62 again, on the one callback property #62 did not cover. `FallbackAction<TResult>` is a
struct with implicit conversions from a constant, `Func<FallbackContext<T>, T>` and
`Func<FallbackContext<T>, ValueTask<T>>`. C# will not apply a user-defined conversion to a lambda,
so a factory must first be assigned to an explicitly typed `Func` variable. The constant form works,
which is why every test and sample uses it and nothing caught this.

The docs had been promising the natural syntax: README's two factory samples (one also used a
`FallbackActionAsync` property that has never existed) and `FallbackAction`'s own XML `<example>`.
Those were corrected to the typed-variable form when #70 retired; `fallback.md` already used it.

**Options**

1. **Additive, no break:** static factories that take the delegate as a parameter, where a lambda
   *does* convert — e.g. `FallbackAction<T>.From(Func<FallbackContext<T>, T>)` and an async
   overload — and/or `AddFallback` overloads taking the factory directly. Fixes the ergonomics
   without touching the shipped surface. **Public API: two to four members.**
2. **#62's route — make it a delegate.** Cleanest end state, but it removes the constant
   conversion (`FallbackAction = "default"`, the form everyone uses) and changes a shipped type.
   That is a 2.0 change.

(1) now, with (2) considered only if a 2.0 happens for other reasons. If the sync and async
factories share a name, probe overload resolution for `async` and expression-bodied lambdas before
settling on it. That is unverified here.

**Effort:** Low.

---

### 9. Synchronous Delays Bypass `TimeProvider` (Untestable)

**Status:** Open
**Type:** Fix
**Target:** post-1.0
**Verified:** 2026-11-30 — `grep -rn 'WaitHandle.WaitOne' src/ --include='*.cs' | grep -v /obj/`
→ two sites: `src/Resilion/Retry/RetryLoop.cs:237` and
`src/Resilion.Chaos/ChaosLatencyStrategy.cs:56`. (Three until #27 merged the two retry copies.)

**Why**

This entry previously claimed that `CancellationToken.WaitHandle` "lazily allocates a
`ManualResetEvent` that is never explicitly disposed … on every retry delay". **That is wrong.** The
handle is allocated **once per `CancellationTokenSource`**, is disposed with the CTS, and for a
default (`CanBeCanceled == false`) token the runtime uses a static never-signalled event with no
allocation at all. Across a retry loop the cost amortises to near zero, and the obvious alternatives
are worse: `Thread.Sleep` loses cancellation responsiveness, spin-polling burns CPU.

**The real defect** is that every synchronous delay in the library waits via
`WaitHandle.WaitOne(delay)`, **bypassing the configured `TimeProvider` entirely**.
`builder.TimeProvider` is this repo's single time-injection seam — it is how every other timing test
uses `FakeTimeProvider`. So **no synchronous delay can be driven by a fake clock, and no sync
timing test can be deterministic.**

It was previously a retry-only problem. `Resilion.Chaos`'s latency strategy has the same shape and
therefore inherits it: `ChaosLatencyStrategy.ExecuteAsync` delays through `_timeProvider` and is
fully `FakeTimeProvider`-driven, while `Execute` cannot be. `ChaosLatencyStrategyTests` works
around it with a short real delay and a comment pointing here.

**Each new synchronous delay added to the library adds a site**, so the fix gets slightly more
valuable each time rather than less.

**Fix**

Needs a sync-waitable abstraction over `TimeProvider` — something that can block the calling thread
for a provider-controlled duration while remaining cancellation-responsive. That is a design change,
not a patch, which is why this is not a 1.0 item. Do it when someone actually needs deterministic
sync timing coverage, or when a third site appears. (#27 took it from three to two; retry's sync
delay now has exactly one call site, in `RetryLoop.Execute`, so the fix is one change there.)

**Effort:** Low to write, medium to design well.

---

### 54. Evaluate Multi-Targeting net9.0 for `System.Threading.Lock`

**Status:** Open
**Type:** Improvement
**Target:** post-1.0
**Verified:** 2026-11-30 — `grep -n 'TargetFramework' src/Directory.Build.props` → `net8.0` (singular);
`grep -rn 'System.Threading.Lock\|NET9_0_OR_GREATER' src/ --include='*.cs'` → 0 hits.

**Why**

.NET 9 introduced `System.Threading.Lock`, a purpose-built synchronization primitive faster than
`lock(object)` under contention. `CircuitBreakerStateMachine.cs:23` and `SlidingWindow.cs:20` both hold
a lock on every call while in the Closed state — the most common state in healthy systems.

**Plan the experiment, not the change.**

The existing `CircuitBreakerLoadBenchmarks` **cannot answer this question** — it is single-threaded,
and `System.Threading.Lock`'s advantage is a contention-path property. Two new benchmarks are required:

1. `LockPrimitiveBenchmarks` — an isolated micro-benchmark that does not reference the library. Two
   standalone copies of `SlidingWindow`'s hot path (record a sample + compute the ratio, inside the
   lock), one per lock type behind `#if NET9_0_OR_GREATER`, with `[Params(1, 4, 16, 64)] int Threads`
   driving concurrent callers against one instance. The benchmarks project already multi-targets
   `net8.0;net10.0`, so this compiles as-is.
2. `CircuitBreakerLoadBenchmarks.Closed_MixedTraffic_Concurrent` with
   `[Params(1, 4, 16, 64)] int Concurrency`. **Needed regardless of this item** — the suite currently
   has no contention coverage for the library's only lock-per-call path.

**Decision rule — agree it before benchmarking, so the outcome isn't negotiated after the numbers
land.** Proceed only if all three hold:

- **(a)** At `Threads >= 16`, `System.Threading.Lock` is **>= 5% faster in mean wall-clock** in the
  micro-benchmark, with non-overlapping confidence intervals.
- **(b)** The same **>= 5%** shows up end-to-end at `Concurrency >= 16`. A micro-benchmark win that
  doesn't survive the full pipeline is not a user-visible win.
- **(c)** At 1 and 4 threads, the new lock is **not more than 2% slower**. The uncontended case is the
  common one; a regression there is a **veto**.

**If it passes**, the code change is trivial but the cost is not: `<TargetFrameworks>net8.0;net9.0</TargetFrameworks>`
affects every src project; `test.yml`'s matrix varies the *SDK*, not the TFM, so it needs a TFM
dimension or the net9.0 assemblies are built but never tested; `ci.yml`'s `aot-verify` hardcodes a
`net8.0` publish path; and `release-nuget.yml` must pack both TFMs. **Keep the change purely
internal** so `PublicAPI.*.txt` stays TFM-invariant.

**Expected outcome: it fails its own gate.** The documented win is concentrated in the uncontended
fast path and in avoiding `Monitor`'s thread-static lookups; clearing 5% at the full-pipeline level,
where an execution is already hundreds of nanoseconds, is a high bar. **If it fails, commit the
numbers to `benchmarks/results/` and rewrite this entry as "Evaluated and rejected", with a link** —
so it stops reading as pending work.

**Effort:** Medium, almost entirely benchmarking time.

---

### 4. Per-Call Delegate Allocation in Pipeline Chain

**Status:** Open
**Type:** Improvement
**Target:** post-1.0
**Verified:** 2026-10-23 — `benchmarks/results/Resilion.Benchmarks.HttpResilienceHandlerBenchmarks-report-github.md`,
full run, not ShortRun. Code location re-checked 2026-11-30 —
`grep -n '_next.ExecuteAsync\|class DelegatingComponent' src/Resilion/PipelineBuilder.cs` → `:325`, `:341`.

**Why**

`DelegatingComponent.ExecuteAsync` (`PipelineBuilder.cs:341`; formerly `StrategyComponent`) creates
the closure `ctx => _next.ExecuteAsync(callback, ctx)` per execution, and its sync twin at `:350`
does the same, so an N-strategy pipeline allocates N closures per call.

**This is now the largest measured gap against Polly**, which is why it has moved from "accepted
tradeoff, revisit if profiling shows it matters" to a priority. `Resilion.Http` was the workload
the earlier write-up predicted would surface it:

| | Total alloc | Over a bare client | Gen0 per 10k ops |
|---|---:|---:|---:|
| Bare `HttpClient` | 960 B | — | 1.14 |
| Polly standard handler | 1,224 B | **264 B** | 1.45 |
| Resilion standard handler | 2,624 B | **1,664 B** | 3.13 |

The headline "2.1× Polly" understates it. The marginal cost of the resilience layer — what the
library actually adds — is **6.3×** Polly's. A faint Gen1 collection appears on Resilion's retry
arm and none on Polly's.

**The previous decision rule was broken. Do not use it.**

It said: act if "Gen0 collections exceed 1 per 10,000 operations". Measured against a baseline,
that threshold fires on a **bare `HttpClient` with no resilience library at all** (1.14), and on
Polly (1.45). A criterion that condemns the control group measures nothing, and running the
benchmark under it would have produced a guaranteed "yes, redesign" carrying no information.

**Corrected decision rule — relative to a control, not absolute.** Pursue the pre-composed
delegate chain only if, at ~1 ms simulated per-call latency:

1. **Throughput:** Resilion's handler is **>= 3% slower** than Polly's on the same pipeline shape.
   Today Resilion is *faster* at zero latency, so this asks whether allocation reverses that once
   real work exists.
2. **GC pressure:** Resilion's Gen0 rate exceeds the **bare-client baseline** by more than **2×**.
   Today it is 2.7× (3.13 vs 1.14), so this would currently trigger — and meaningfully, because
   the baseline is subtracted out.
3. **Promotion:** any sustained Gen1 or Gen2 activity attributable to the pipeline. Per-call
   closures should die in Gen0; promotion means something is surviving and is worth understanding
   whatever the throughput numbers say.

**Open question before writing the benchmark: should it be concurrent?** Every benchmark in this
repo is single-threaded, and allocation pressure is a concurrent phenomenon — one thread allocating
1.6 KB/ms is nothing, two hundred in-flight requests doing the same is ~320 MB/s. Single-threaded
measurement may be the reason this item looked harmless for as long as it did.

**Note on scope.** The fix "requires complex generic type threading and may not be feasible without
sacrificing API simplicity" — in a library whose pitch is simplicity, that remains close to
disqualifying. The realistic outcome may be to accept the cost with the numbers documented, rather
than to redesign. Deciding that honestly still needs the benchmark above.

---

## P2 — Backlog

### 45. Telemetry Enrichment

**Status:** Open
**Type:** Feature
**Target:** unscheduled
**Depends on:** #56 (span coverage must be complete first)
**Verified:** 2026-11-30 — `grep -n 'static readonly' src/Resilion/Telemetry/ResilionTelemetry.cs`
→ `Meter`, `ActivitySource` and all seven counters (including `ChaosInjections`, added with #40) are
static; no per-pipeline hook exists.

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

**Effort:** High. This is the most invasive item in the backlog: every emit site in every strategy.

---

### 11. Hedging: O(N²) `Task.WhenAny` Continuation Registration

**Status:** Open
**Type:** Improvement
**Target:** unscheduled
**Depends on:** #54 (the clean fix is net9.0+ only)
**Verified:** 2026-11-30 — `grep -n 'Task.WhenAny\|Task.WhenEach' src/Resilion/Hedging/HedgingStrategy.cs`
→ `WhenAny` at `:65`, `:66`, `:137`, `:363`; no `WhenEach`.

**Why**

This entry was previously titled "memory leak". **That overstates it.** `WaitForBestOutcome`
(starting `:352`) calls `Task.WhenAny(remaining)` once per iteration, so it registers O(N²) continuations
where N = `MaxHedgedAttempts`, and continuations from earlier iterations attached to still-pending
tasks are never deregistered. But N is a small user-chosen constant (typically 2–3), the cleanup in
`finally` awaits all tasks, and it only "leaks" if an attempt never completes — in which case the
attempt's own `Task` is already leaked and the continuation is the least of the problem.

**Fix**

`Task.WhenEach` is the clean answer, and it is **net9.0+ only** — hence the dependency on #54's
multi-targeting decision.

**Do not hand-roll a net8-compatible equivalent.** A `ContinueWith` + `SemaphoreSlim` +
`ConcurrentQueue` implementation trades a bounded O(N²) continuation registration for *more*
allocations at the N this code actually runs at. Net negative. That analysis is recorded here so the
next reader doesn't redo it.

**Do not "simplify" the other `WhenAny` sites.** `:65-66` is the hedging-delay race and is correct as
written — the comment at `:70-73` explains why it deliberately awaits the stored task rather than
calling `WhenAny` twice. `:137` is the cleanup timeout.

**Effort:** Medium, and gated.

---

### 5. CancellationTokenSource Pooling for Timeout

**Status:** Open
**Type:** Improvement
**Target:** unscheduled
**Verified:** 2026-11-30 — `grep -n 'CreateLinkedTokenSource\|CreateTimer' src/Resilion/Timeout/TimeoutStrategy.cs`
→ CTS at `:35` (async) and `:136` (sync), timer at `:55` and `:156`; one of each per execution, on
both paths.

**Why**

The Timeout strategy allocates one `CancellationTokenSource` per execution.
`CancellationTokenSource.TryReset()` (since .NET 6) enables pooling — reset and reuse instead of
allocating.

**The missing measurement**

There is no isolated timeout benchmark at all. Add a `TimeoutAllocationBenchmarks` with (a) `AddTimeout`
alone on the happy path where the timeout never fires, and (b) the same where it **does** fire — the
case where `TryReset()` returns `false` and pooling yields nothing.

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

### 64. Synchronous Handler Invocation Is Internal

**Status:** Open
**Type:** Improvement
**Target:** unscheduled
**Verified:** 2026-11-30 — `grep -n 'public delegate\|internal static void InvokeSync' src/Resilion/ResilienceEventHandler.cs`
→ the handler is a `public delegate` (`:38`); only the `InvokeSync` helper (`:66`) is `internal`.

**Why**

An earlier version of this entry said a user's `OnRetry` could only be *replaced*, never wrapped.
That stopped being true when `ResilienceEventHandler<TArgs>` became a public delegate (#62).
Anyone can now wrap a user handler and await it:

```csharp
var user = options.OnRetry;
options = options with { OnRetry = async e => { Observe(e); if (user is { } u) await u(e); } };
```

The remaining gap is on the **synchronous** path. `InvokeSync` is internal (its logic now lives in
`Internal/SyncOverAsync`, shared with async fallback factories since #70), and it is what runs a
handler to completion on a blocked thread without deadlocking: it clears the
`SynchronizationContext` and leaves a non-default `TaskScheduler` before blocking. An
out-of-package custom strategy that invokes a user handler from its own `Execute` has to duplicate
that handling, or it deadlocks under WPF, WinForms or a custom scheduler.

`Resilion.Http`'s `HttpAttemptTracker` is **not** an example of this limit. It disposes responses
from losing attempts, including hedged stragglers that answer after the handler returns. `OnRetry`
never sees those stragglers. For a pipeline passed to `AddResilienceHandler`, the handler never
holds the options it would need to wrap. So the tracker would exist either way.

**Fix:** expose `InvokeSync` publicly, as an extension on the delegate. **Public API: one method.**

**Effort:** Low.

---

## P3 — Low priority / blocked

### 69. No Chaos Injection on the Standard HTTP Handler

**Status:** Open
**Type:** Feature
**Target:** unscheduled
**Verified:** 2026-11-30 — `grep -n 'Chaos' src/Resilion.Http/*.cs src/Resilion.Http/Internal/*.cs`
→ no matches. `HttpStandardResilienceOptions` exposes `RateLimiter`, `TotalRequestTimeout`,
`Retry`, `CircuitBreaker`, `AttemptTimeout` and `RequestReplay`, with no chaos hook.

**Why**

`AddStandardResilienceHandler` builds a fixed five-strategy pipeline, so there is no way to inject
chaos into it. That is the pipeline most users will actually run, and therefore the one most worth
testing — "does my standard handler really retry a 503?" is answerable only by making a 503 happen.

**There is a real workaround, which is why this is unscheduled rather than P1:**
`AddResilienceHandler(key, builder => …)` takes a pipeline you compose yourself, so you can
reproduce the standard shape and add chaos innermost. The cost is that you now maintain a copy of
the standard pipeline's defaults, which will drift from ours.

**Options**

1. **A `Chaos` property on `HttpStandardResilienceOptions`**, appended innermost when set. Smallest
   surface, but it puts a `Resilion.Chaos` type on a `Resilion.Http` options class, which would
   make `Resilion.Http` depend on `Resilion.Chaos` — a chaos dependency for every HTTP consumer.
   Probably disqualifying on its own.
2. **A separate `AddStandardResilienceHandlerWithChaos` in a `Resilion.Http.Chaos` package**, which
   depends on both and keeps the base package clean. More packaging for a testing-only feature.
3. **Expose the standard pipeline's configuration as a reusable builder action**, so a caller can
   compose it with their own additions without copying the defaults. Solves the drift problem
   generally, not just for chaos, and adds no cross-package dependency.

(3) looks best and is the only one that helps anyone not doing chaos. Do not start any of them
without deciding which.

---

### 48. Benchmark CI on PRs

**Status:** Open
**Type:** Infrastructure
**Target:** unscheduled
**Verified:** 2026-11-30 — `ls .github/workflows/` → `ci.yml`, `release-nuget.yml`, `test.yml`; no
benchmark workflow.

**Why**

[benchmarks/results/README.md](../benchmarks/results/README.md) is only updated when someone manually
runs the suite and commits the numbers. Nothing catches a PR that regresses performance between those
runs.

**Design — the constraint determines everything.** GitHub-hosted runners are far too noisy, and
differ from whoever committed the current numbers, for a committed-baseline comparison to mean
anything. **So compare PR-vs-merge-base within the same job on the same runner:** check out the
merge-base, run the suite, check out the PR head, run the same suite, diff. Two benchmark runs per PR
(~+10–20 min with `--job short`). A cross-machine comparison against committed numbers will produce
false alarms until people stop reading the output.

Compare with a `jq` step over the two `*-report-full.json` files — no extra tooling. Flag a benchmark
when `Statistics.Mean` regressed **> 10%** **and** the PR mean falls outside the base run's
`[Mean − 2·StandardError, Mean + 2·StandardError]`; or when `BytesAllocatedPerOperation` increased **at
all** for a benchmark currently at 0 B, or **> 15%** otherwise.

**Rollout:** `continue-on-error: true` plus a sticky PR comment. **Do not fail the build initially.** A
benchmark job that fails spuriously gets ignored, then disabled, then deleted — worse than not having
it. Start with `workflow_dispatch` plus nightly-against-master (cheap, catches drift, zero PR latency)
and add the `pull_request` trigger only once the suite has proven stable.

**Honest priority:** the lowest-value item in this file for a library at 1.0 with no users yet, and two
benchmark runs per PR is a real recurring cost.

**Effort:** Low.

---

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

### 66. Synchronous ExecuteOutcome

**Status:** Open
**Type:** Feature
**Target:** unscheduled
**Verified:** 2026-11-30 — `Pipeline<TResult>` (`PipelineOfT.cs:111`) and `Pipeline` (`Pipeline.cs:191`)
expose `ExecuteOutcomeAsync` but no sync equivalent; `ResilienceHandler.cs:86` throws
`NotSupportedException` for `Send`.

**Why**

`ExecuteOutcomeAsync` is what lets a caller see the winning outcome without it being thrown, which
is how `Resilion.Http` identifies the response to keep and disposes the rest. There is no
synchronous counterpart, so `HttpClient.Send` cannot be supported without either leaking responses
or behaving differently from the async path — it throws `NotSupportedException` instead.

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
| 71 | `AddResiliencePipeline<TOptions>` emits IL2091 under Native AOT | Fixed in 1.0.0 (`e486310`) — `DynamicallyAccessedMembers` on both configurators and the four public overloads. Re-verified 2026-11-30: AOT publish of the samples emits no IL warnings. See CHANGELOG `[1.0.0]`. |

---

See also: [tradeoffs.md](tradeoffs.md) — accepted design imperfections with reasoning for why they
won't be fixed, and [verification.md](verification.md) — the commands that back every factual claim in
this file.
