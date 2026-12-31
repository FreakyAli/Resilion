# Known Tradeoffs

Accepted design imperfections where the fix is worse than the problem, or the issue is theoretical rather than practical. Each entry explains what the tradeoff is, why it's acceptable, and what to watch for.

For items we *plan to fix*, see [future-plans.md](future-plans.md).

---

## Null implicit conversion creates "successful" null outcome

`Outcome<string> o = (string)null;` creates a success outcome with a null result.

**Why it's acceptable:** Consistent with `Task.FromResult<string>(null)` — a completed task with null is valid in .NET. For non-nullable value types this can't happen. For reference types, null is a legal value.

**Watch for:** User code that assumes `outcome.IsSuccess` means `outcome.Result` is non-null. Use `TryGetResult` and null-check the result.

**Location:** [Outcome.cs](../src/Resilion/Outcome.cs) — `implicit operator`

---

## DelegatingComponent does not dispose composed pipeline resources

When pipelines are composed via `AddPipeline()`, the `DelegatingComponent` does not dispose the inner component.

**Why it's acceptable:** The inner pipeline may be shared — the same pre-built `Pipeline` can be flattened into multiple builders. Disposing the inner would break all other compositions sharing it. Ownership belongs to whoever created the original pipeline.

**Watch for:** If you compose pipelines, dispose the source pipelines separately when they're no longer needed. The composed pipeline's `Dispose()` only disposes strategies it directly owns.

**Location:** [PipelineBuilder.cs](../src/Resilion/PipelineBuilder.cs) — `DelegatingComponent.Dispose()`

---

## ResilienceContextPool cap is approximate

The cap check (`Interlocked.Increment(ref _count) <= _maxPoolSize`) followed by `_pool.Add(context)` is a TOCTOU race — concurrent `Return()` calls can overshoot `_maxPoolSize` unboundedly. The excess contexts are held in the `ConcurrentBag` and are never collected — `Rent` via `_pool.TryTake` is the only removal path.

`_maxPoolSize` defaults to 256 but is configurable via `new ResilienceContextPool(maxPoolSize)` — the shared `ResilienceContextPool.Shared` instance always uses the default.

**Why it's acceptable:** The cap is a heuristic, not a hard limit. Enforcing it exactly would require a lock on every return for zero practical benefit. Under burst traffic the pool might grow beyond the target, but this is transient and trades memory for lock-free concurrent access. The contexts are small (~200 bytes) and in steady state the pool converges to size. The alternative — `ConcurrentBag.Count` with exact enforcement — is worse because `Count` itself is expensive (it enumerates every thread-local queue).

**Watch for:** Don't rely on the pool staying at or under its configured cap. It's a soft cap. Under sustained traffic, the pool size may exceed the target.

**Location:** [ResilienceContextPool.cs](../src/Resilion/ResilienceContextPool.cs) — `Return()`

---

## ~~Timeout cancellation classification has a narrow race window~~ — FIXED

This was a solvable issue, not a true tradeoff. It was tracked as future-plans #46, fixed by
recording the first cancellation cause atomically, and that entry has since been retired. The cost
of the fix is the next entry below; see `CHANGELOG.md`.

---

## ~~Timeout pays an allocation for race-free cancellation classification~~ — FIXED

The per-execution `CancellationCause` object is gone. Since future-plans #5 the cause is a field of
the pooled timeout slot, set by compare-and-swap exactly as before, so classification stays
race-free and a timeout-only pipeline's happy path allocates 120 B instead of 320 B. A cancellable
caller token still costs one registration. The new tradeoff that pooling brings is the next entry.

**Location:** [TimeoutSlot.cs](../src/Resilion/Timeout/TimeoutSlot.cs)

---

## A pooled timeout token outlives its execution

With `TimeProvider.System`, the timeout strategy reuses its `CancellationTokenSource`; with any
other provider, including `FakeTimeProvider`, it does not. When an execution ends without timing
out, the source is reset with `TryReset()` and handed to a later execution, so the token the
callback saw as `context.CancellationToken` is the same instance a later, unrelated execution
uses.

Code that keeps that token after the pipeline has returned therefore observes the later
execution's state. Fire-and-forget work started inside the callback with the context's token can
be cancelled when some other call times out. Registrations made before the reset are dropped by
`TryReset()` and never run; one made afterwards on a kept token belongs to whichever execution
holds the source by then. Before pooling, a kept token went quiet instead: its source was
disposed and never cancelled.

**Why it's acceptable:** the token is scoped to the execution, and work meant to outlive it should
not use it; that work was already unprotected by the timeout once the pipeline returned. In exchange
every timeout that does not fire allocates 200 B less and runs 16–27% faster single-threaded.

**Watch for:** background work started from a pipeline callback. Give it its own token, or
`CancellationToken.None`, not `context.CancellationToken`.

**Location:** [TimeoutSlot.cs](../src/Resilion/Timeout/TimeoutSlot.cs)

---

## ~~Per-call delegate allocation in pipeline chain~~ (FIXED, future-plans #4)

Each strategy used to receive a closure, `ctx => _next.ExecuteAsync(callback, ctx)`, built per
call, so N strategies cost N closures plus N delegates, about 96 bytes each. The chain is now
pre-composed: every component builds its "next" delegate once and reads the user's callback from
an internal slot on the context. The chain itself now adds nothing per strategy; what remains is
per call, plus whatever an individual strategy needs, such as the timeout costs described above. See
[architecture.md](architecture.md#per-call-pipeline-overhead-the-pre-composed-chain) for how, and
for the rules that keep the slot safe.

**What remains, and why it is accepted.** Three shapes still take the closure path, by design:

- **After a custom strategy.** A custom strategy may call `next` with a context of its own, which
  would not carry the slot, so it, and everything after it in the chain, gets per-call closures.
- **Inside `AddPipeline`.** A composed pipeline's components are shared with its standalone use and
  cannot assume the slot holds their callback.
- **A second execution on the same context** while the first is still running: a callback that
  executes another pipeline with the context it was given.

Each fallback is exactly the old behaviour, so the cost of an unusual shape is the old allocation,
never a wrong callback. The per-call terminal closure that wraps your delegate (and its state) is
still allocated once per call in every case; removing it would mean changing the execute API.

**Measured:** standard HTTP handler 2,240 B to 1,832 B per call (2,952 B to 2,376 B and 7% faster with a retry); typed retry 192 B to 96 B; 64 calls in flight 4.34 KB to 3.94 KB, with 12% fewer Gen0 collections. The one regression, an untyped four-strategy pipeline ~4% slower while allocating 26% less, is explained in [benchmarks/results](../benchmarks/results/README.md#pre-composed-chain-future-plans-4).
