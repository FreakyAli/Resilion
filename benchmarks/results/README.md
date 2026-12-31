# Benchmark Results

Captured from `dotnet run -c Release --project benchmarks/Resilion.Benchmarks -- --job short`
(BenchmarkDotNet `ShortRun`: 3 iterations, 3 warmup — a real, statistically-averaged job, not
`--job dry`'s single iteration, but lower-confidence than the full default job). Run on:

- BenchmarkDotNet v0.14.0
- Apple M4 Pro, 14 cores, macOS (Darwin 25.6.0)
- .NET 8.0.11, Arm64 RyuJIT AdvSIMD

For a statistically rigorous run (default BenchmarkDotNet job — full pilot/warmup/actual
stages), drop `-- --job short` and expect it to take significantly longer (each of the ~22
benchmark methods individually calibrates its iteration count, which for near-zero-cost
operations like `DirectCall` can itself take several minutes).

Full per-class output (including method docs) is in the sibling `.md` files in this directory.

## Pipeline overhead (happy path, no failures)

| Benchmark | Mean | Allocated |
|-----------|-----:|----------:|
| Direct call (no pipeline) | ~0 ns | 0 B |
| Resilion — empty pipeline | 80 ns | 96 B |
| Polly — empty pipeline | 69 ns | 0 B |
| Resilion — single retry | 128 ns | 120 B |
| Polly — single retry | 180 ns | 0 B |
| Resilion — composite (Timeout+Retry+CB+Timeout) | 395 ns | 192 B |
| Polly — composite (same shape) | 755 ns | 0 B |
| Resilion — single retry, **sync** | 57 ns | 120 B |

Re-measured 2026-12-30 with `--job medium` after future-plans #5 pooled the timeout's cancellation
source and timer; the composite was 498 ns / 832 B on 2026-11-30, after #4 (see
[Pre-composed chain](#pre-composed-chain-future-plans-4) below). Resilion's happy-path allocation is
non-zero (Polly.Core's is zero here). Its wall-clock time is lower on the retry and composite
shapes, and higher on the empty pipeline (80 ns against 69 ns). What it allocates is per call, not
per strategy: the wrapper around your delegate, and what individual strategies need, such as the
inner timeout's registration on the outer timeout's token (see
[Timeout allocation](#timeout-allocation-future-plans-5)).

**History, before #4.** The composite figure once moved from 393 ns / 976 B to 476 ns / 1120 B. Two
things changed, and it is worth separating them:

- **976 B → 1120 B is a real regression, and deliberate.** The composite total is measured; the
  breakdown that follows is **attribution**, not a separate measurement, and no benchmark report
  in this directory isolates it. The Timeout strategy now records which cause cancelled its linked
  token first, so user cancellation can no longer be misclassified as a timeout under a race. That
  is attributed as 32 B per timeout plus a `CancellationToken` registration when the token
  reaching that timeout can be cancelled; the outer timeout replaces the context token with a
  cancellable one, so the **inner** timeout is taken to pay the registration too, accounting for
  144 B on this two-timeout shape rather than 64 B. The 360 B → 392 B timeout-only figure comes
  from an ad-hoc run that was not committed; `TimeoutAllocationBenchmarks` (future-plans #5) has
  since confirmed the 392 B.
- **393 ns → 476 ns is mostly not that change.** Re-measuring the unmodified code on this machine
  today gives 431 ns, not 393 ns, so roughly half the apparent slowdown is run-to-run drift in the
  `ShortRun` configuration rather than the fix. Treat cross-run wall-clock deltas under `ShortRun`
  (3 iterations) as indicative only; allocation figures are deterministic and comparable.

## HttpClient handler overhead

`Resilion.Http`'s standard handler against `Microsoft.Extensions.Http.Resilience` 8.10.0, both
through a real `IHttpClientFactory` graph with an in-memory primary handler, so no socket is
touched and what remains is pipeline plus per-request bookkeeping.

This table is a `MediumRun` (`--job medium`: 2 launches × 15 iterations after 10 warmups), not a
`ShortRun`. To reproduce:

```bash
dotnet run -c Release -f net8.0 --project benchmarks/Resilion.Benchmarks -- --filter '*HttpResilience*' --job medium
```

At three iterations (`--job short`) the error bars were ±25% and could not separate the two
libraries; here the relative error ranges from **0.36% to 2.09%** per row (widest on Resilion's
happy path), which is what makes the differences below separable at all.

| Benchmark | Mean | Allocated |
|-----------|-----:|----------:|
| Bare `HttpClient` (no resilience) | 222 ns | 800 B |
| Resilion — standard handler, happy path | 1,044 ns | 1,832 B |
| Polly — standard handler, happy path | 1,160 ns | 1,224 B |
| Resilion — standard handler, one retry | 1,499 ns | 2,376 B |
| Polly — standard handler, one retry | 1,750 ns | 1,576 B |

Re-measured 2026-11-30, `--job medium`, after future-plans #4 and #73.

**Time:** Resilion is 10% faster on the happy path and 14% faster when a retry fires — real, and
irrelevant in practice beside 1–100 ms of production I/O.

**Allocation:** over the 800 B a bare client already allocates, Resilion's handler adds 1,032 B
against Polly's 424 B — 2.4×, down from 6.3× in the first measurement once the strategy chain
stopped allocating per strategy (#4). What remains is per request: the wrapper around the send
delegate, the context's request bookkeeping, and the attempt tracker that disposes discarded
responses.

**This is the zero-latency case, and it flatters Polly.** Real calls suspend; once they do, async
state machines dominate and Resilion allocates *less* than Polly — see
[Under realistic latency](#under-realistic-latency-and-concurrently-future-plans-4).

Both arms were equalised deliberately, and the comparison is worthless without this:

- **Five strategies against five.** Polly 8.x's standard handler enables a 1000-permit concurrency
  limiter by default and Resilion's does not, so the Resilion arm enables one explicitly.
- **Retry present in both, in every benchmark.** Polly validates `MaxRetryAttempts >= 1` and
  Resilion permits 0; disabling it on the happy-path arm would have given Resilion a four-strategy
  pipeline against Polly's five — a structural advantage reported as a speed one.
- **Circuit breaker present but never opening.** The retry arm fails every request once, a
  sustained ~50% failure rate that trips both libraries' 10%-over-100-samples defaults and aborts
  the run, so the threshold is raised to 1.0 on both rather than removing the strategy.
- Zero retry delay on both; each benchmark disposes the response it receives.

## Real-world scenario patterns

| Benchmark | Mean | Allocated |
|-----------|-----:|----------:|
| Resilion — HTTP client pattern (Timeout+Retry+CB) | 324 ns | 584 B |
| Polly — HTTP client pattern (same shape) | 397 ns | 0 B |
| Resilion — DB query pattern (Fallback+Timeout+Retry) | 278 ns | 584 B |
| Polly — DB query pattern (same shape) | 256 ns | 0 B |
| Resilion — DB query, fallback triggered | 50.3 ms | 2990 B |
| Resilion — Hedging, fast response | 10.8 μs | 2909 B |
| Resilion — HTTP client, **sync** | 195 ns | 584 B |
| Resilion — DB query, **sync** | 176 ns | 584 B |
| Resilion — DB query, **sync**, fallback triggered | 51.5 ms | 1867 B |

Sync execution is consistently *faster* than async for the same pipeline shape — the payoff of
a real sync path (`Thread.Sleep`, no `Task` machinery) rather than sync-over-async.

Both timeout-bearing shapes moved from 552 B to 584 B: exactly +32 B, one per Timeout strategy,
from race-free cancellation classification. These pipelines contain a single timeout and are
executed without a caller token, so they pay the recording object and not the token registration —
see the two-timeout composite in the section above for the shape that pays both, and
[tradeoffs.md](../../docs/tradeoffs.md) for why.

Wall-clock figures here shifted more than allocation did, and should not be read as a like-for-like
regression: re-measuring *unmodified* code on this machine produced up to ~10% run-to-run variation
under `ShortRun` (3 iterations). Allocation is deterministic and comparable across runs; timing at
this configuration is indicative only.

**Note on the "fallback triggered" rows:** these jumped from microseconds to tens of
milliseconds partway through this project. Not a performance regression — the DB-query
pipeline's strategy order was `Timeout → Retry → Fallback` (Fallback innermost), so Fallback
caught every failure before Retry ever saw one, silently making the configured retry a no-op.
The new `ThrowOnOrderingErrors` validation (default on) caught this while re-verifying the
benchmark suite; the pipeline is now `Fallback → Timeout → Retry`, so it actually exercises the
one configured retry (with its 50ms linear delay) before falling back — which is what these
numbers now measure honestly.

## Retry loops (future-plans #27)

All four retry loops — untyped/typed × async/sync — on the happy path and on a path that retries
twice before succeeding (`RetryLoopBenchmarks`, `RetryDelay.None` so the loop is measured, not a
timer). Run with `--job medium -f net8.0` on the same machine, back to back, once on the four
independent loops and once on the shared `RetryLoop` that replaced them:

| Benchmark | Four loops | Shared loop | + `DelayGenerator` (#63) | Allocated (all) |
|-----------|-----------:|------------:|-------------------------:|----------------:|
| Untyped, async, happy path | 134 ns | 133 ns | 130 ns | 192 B |
| Untyped, sync, happy path | 54 ns | 62 ns | 61 ns | 192 B |
| Typed, async, happy path | 125 ns | 127 ns | 126 ns | 192 B |
| Typed, sync, happy path | 59 ns | 60 ns | 59 ns | 192 B |
| Typed, async, two retries | 214 ns | 243 ns | 253 ns | 216 B |
| Typed, sync, two retries | 83 ns | 93 ns | 100 ns (±11) | 216 B |

The third column is the current code: #63 added a per-retry `DelayGenerator` check and passes the
outcome into delay computation. It leaves the happy path untouched (the delay is only computed on
a retry) and costs a further ~5 ns per retry, with no allocation.

**The merge costs a few nanoseconds and no bytes, and that was accepted deliberately.** The loop is
parameterized by a struct policy so the JIT specializes it, and the allocation column proves no
closure was introduced. The remaining cost is shared-generic dispatch into the policy for
reference-type results. Per retry it is ~5–15 ns beside a backoff delay that is normally
milliseconds; in exchange there is one loop to change instead of four, which is what a fix to
any one of them, or #63's outcome-aware delay, needs. The untyped exception-retry rows are
omitted from the table: at ~87 µs they measure exception throwing, and they did not move.

Full output: [`Resilion.Benchmarks.RetryLoopBenchmarks-report-github.md`](Resilion.Benchmarks.RetryLoopBenchmarks-report-github.md)
(the current-code run).

## Under realistic latency, and concurrently (future-plans #4)

The handler comparison above answers from memory, so every call completes synchronously. Real
calls do not. `HttpLatencyBenchmarks` gives each call ~1 ms of simulated backend latency and runs
it one at a time and 64 in flight, against the same pipeline shapes (`--job medium`, net8.0):

| Benchmark | Mean | vs bare client | Gen0 / 1k ops | Gen1 / 1k ops | Allocated |
|-----------|-----:|---------------:|--------------:|--------------:|----------:|
| Bare client, sequential | 1,189 μs | 1.00 | – | – | 1.34 KB |
| Resilion standard handler, sequential | 1,204 μs | 1.01 | – | – | 3.98 KB |
| Polly standard handler, sequential | 1,206 μs | 1.01 | – | – | 4.81 KB |
| Bare client, 64 in flight | 19.5 μs/op | 1.00 | 0.15 | – | 1.31 KB |
| Resilion standard handler, 64 in flight | 21.3 μs/op | 1.09 | 0.46 | 0.12 | 3.94 KB |
| Polly standard handler, 64 in flight | 23.3 μs/op | 1.19 | 0.64 | 0.21 | 5.37 KB |

Each workload has its own baseline: a 64-in-flight row's ratio is against the bare client at 64 in
flight, not against the sequential one.

(After #4. Before it, Resilion allocated 4.34 KB with Gen0 0.52 at 64 in flight. Gen1 has read
between 0.09 and 0.12 across runs on both sides of #4, so it is not a measured difference.)

The zero-latency picture inverts. Once calls genuinely suspend, async state machines are boxed on
both sides, and Polly allocates *more* than Resilion — 5.37 KB against 3.94 KB per call in
flight, with more Gen0 and Gen1 collections. Resilion's per-strategy closures (gone since #4) were
never what dominated a suspended call. With 64 calls in flight both libraries show Gen1
promotions the bare client does not: per-request state that is alive across a collection, which
any in-flight async work has.

## Pre-composed chain (future-plans #4)

Before and after the strategy chain stopped allocating a closure per strategy per call. Same
machine (the one at the top of this page; .NET 8.0.11, BenchmarkDotNet 0.14.0), back to back, the
same command for both:

```bash
dotnet run -c Release -f net8.0 --project benchmarks/Resilion.Benchmarks -- --job medium --filter \
  '*PipelineOverheadBenchmarks*' '*HttpResilienceHandlerBenchmarks*' \
  '*RetryLoopBenchmarks.*HappyPath*' '*RetryLoopBenchmarks.Typed_*' '*HttpLatencyBenchmarks*'
```

**Before** ran on a copy of the tree immediately before the change, on top of `a217d9f`; **after**
on the tree committed as `ff0e2e5`, with the full test suite passing. Both reports, with every
statistic BenchmarkDotNet records, are in [`precomposed-chain/`](precomposed-chain/). They predate
`HttpLatencyBenchmarks`' per-workload baselines, so their 64-in-flight ratio column is against the
sequential bare client; the means and allocations are unaffected.

| Benchmark | Before | After |
|-----------|-------:|------:|
| Standard HTTP handler, happy path | 1,063 ns / 2,240 B | 1,044 ns / **1,832 B** |
| Standard HTTP handler, one retry | 1,604 ns / 2,952 B | **1,499 ns / 2,376 B** |
| Typed retry, async happy path | 125 ns / 192 B | 123 ns / **96 B** |
| Typed retry, sync happy path | 58 ns / 192 B | **51 ns / 96 B** |
| Typed retry, sync, two retries | 93 ns / 216 B | **82 ns / 120 B** |
| Untyped retry (pipeline overhead), async | 129 ns / 192 B | 126 ns / **120 B** |
| Untyped composite (Timeout+Retry+CB+Timeout) | **477 ns** / 1,120 B | 498 ns / **832 B** |
| HTTP, 64 in flight | 4.34 KB, Gen0 0.52 | **3.94 KB, Gen0 0.46** |

Every shape allocates less; typed pipelines — the HTTP handlers among them — are also faster. **One
regression, kept and stated:** the untyped composite is ~4% (21 ns) slower, with non-overlapping
intervals. An untyped pipeline serves any result type, so each component checks the type of its
cached delegate on every call, and for a reference-type result that check runs through shared
generic code. It is the price of a pipeline that is not bound to one result type; a typed pipeline
does not pay it.

## Timeout allocation (future-plans #5)

`TimeoutAllocationBenchmarks`, `--job medium`, net8.0, Apple M4 Pro (14 cores), 2026-12-30.
Before is the unmodified strategy and after the pooled one, run back to back in one session:

| Benchmark | Before | After |
|-----------|-------:|------:|
| Empty pipeline | 79 ns, 96 B | 77 ns, 96 B |
| Timeout, happy path (never fires) | 193 ns, 320 B | 162 ns, 120 B |
| Timeout, happy path, sync `Execute` | 132 ns, 320 B | 96 ns, 120 B |
| Timeout, happy path, every core at once | 264 ns, 321 B | 255 ns, 121 B |
| Timeout fires | 1.34 ms ± 26 µs, 2,141 B | 1.37 ms ± 13 µs, 2,149 B |
| `CancellationTokenSource` + `ITimer` alone | 42 ns, 168 B | 43 ns, 168 B |

The decision rule, fixed before measuring, was: the pair must be over 25% of a timeout-only
pipeline's bytes, and pooling must remove at least 20% with no wall-clock regression. The pair
was **52%** of the happy path's 320 B (it had been 43% of 392 B before the pre-composed chain);
pooling removes **62%**, and every happy-path time improved. The firing path cannot reuse a
cancelled source, so it is unchanged within noise. The parallel row is per operation, 4,096
operations spread over all cores.

Two versions failed the rule before this one, measured the same way:

- **Disarming the timer when the execution completes** cost a timer-queue operation per call: sync
  113 → 173 ns. The timer is now left armed; a callback that finds the slot idle does nothing.
- **One shared fast slot** made every core contend on it: 262 → 275 ns on the parallel row, with
  non-overlapping intervals. Each thread now keeps its own slot, with a shared array behind it.

The pooled version's safety argument and its one behaviour change are in
[tradeoffs.md](../../docs/tradeoffs.md#a-pooled-timeout-token-outlives-its-execution).

## Lock primitive (future-plans #54 — rejected)

`LockPrimitiveBenchmarks` compares `lock(object)` with .NET 9's `System.Threading.Lock` on a
standalone copy of `SlidingWindow.RecordAndGetRatio`, 64,000 operations split across 1–64
persistent threads (`--job medium`, net9.0; run with
`BenchNet9=true dotnet run -c Release -f net9.0 --project benchmarks/Resilion.Benchmarks -- --filter '*LockPrimitiveBenchmarks*' --job medium`):

| Threads | `lock(object)` | `System.Threading.Lock` | Ratio |
|--------:|---------------:|------------------------:|------:|
| 1 | 16.35 ± 0.16 ns | 14.39 ± 0.08 ns | 0.88 |
| 4 | 23.48 ± 0.37 ns | 24.21 ± 0.29 ns | 1.03 |
| 16 | 29.28 ± 0.16 ns | 29.77 ± 0.57 ns | 1.02 |
| 64 | 45.23 ± 1.78 ns | 44.27 ± 0.43 ns | 0.98 |

The gate agreed before measuring required >= 5% faster at 16+ threads with non-overlapping
intervals, and no more than 2% slower at 1 and 4. It fails both: no contended win at all, and a
3% loss at 4 threads with non-overlapping intervals, which was a veto on its own. The only win is
uncontended. Multi-targeting net9.0 for this is not worth its CI and packaging cost.

## Circuit breaker under contention

`CircuitBreakerContentionBenchmarks` — the Closed-state lock under concurrent callers, end to
end, with failures as results rather than exceptions so the lock is visible (`--job medium`,
net8.0, 192 B/op throughout):

| Concurrent callers | Mean per call |
|-------------------:|--------------:|
| 1 | 72 ns |
| 4 | 147 ns |
| 16 | 276 ns |
| 64 | 310 ns |

The suite's lock-contention coverage through the real strategy. `HttpLatencyBenchmarks` also runs
64 calls in flight and `LockPrimitiveBenchmarks` up to 64 threads, but neither contends on the
circuit breaker's own lock. Per-call cost grows ~4× from 1 to 16 callers and then flattens.

## Benchmark CI

`.github/workflows/benchmarks.yml` benchmarks a base commit and the head commit back to back on
the same runner and compares them: a benchmark is flagged when its mean regresses > 10% and falls
outside the base's ±2·SE, or its bytes/op grow from 0 or by > 15%. It runs on manual dispatch and
nightly against master, writes to the job summary, and never fails the build — see future-plans
#48 for why it starts that cautiously.

## Circuit breaker under load

| Benchmark | Mean | Allocated |
|-----------|-----:|----------:|
| Closed state, ~20% mixed failure traffic | 7.4 μs | 677 B |

Every call in this benchmark exercises `SlidingWindow.RecordAndGetRatio` under its lock — this
is the number to watch if you suspect lock contention under high-throughput circuit breaker
usage.

## Context pooling

| Benchmark | Mean | Allocated |
|-----------|-----:|----------:|
| Allocate a new `ResilienceContext` | 5.1 ns | 72 B |
| Rent + return from `ResilienceContextPool` | 19.2 ns | 0 B |

Pooling trades ~14ns of extra CPU time (pool bookkeeping) for eliminating the 72-byte allocation
entirely — a clear win under any sustained load where GC pressure matters more than a few
nanoseconds per call.

## GC pressure (100,000 executions in one batch)

| Benchmark | Mean | Gen0 collections | Allocated |
|-----------|-----:|------------------:|----------:|
| Resilion — 100k happy-path retries | 11.4 ms | 2281 | 19.2 MB |
| Polly — 100k happy-path retries | 16.5 ms | 0 | 23 B |

Resilion is ~1.4x faster in wall-clock time for this workload, at the cost of measurably more
Gen0 collections from the per-call closure allocations (see the pipeline-overhead section
above). Polly.Core's zero-allocation happy path avoids this entirely. Whether the tradeoff
matters depends on your workload — if you're already doing real I/O per call (the overwhelmingly
common case), the GC cost here is unlikely to be the bottleneck.
