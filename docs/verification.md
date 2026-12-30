# Claim Verification

Every factual claim in [future-plans.md](future-plans.md), [tradeoffs.md](tradeoffs.md),
[telemetry.md](telemetry.md) and [architecture.md](architecture.md) about *what the code currently
does* must be re-verified with a command from this file before it is written or re-asserted.

**Never assert "grep confirms X" without pasting the command and its output into the PR
description.** This file exists because `future-plans.md` once carried three items documented twice
with opposite verdicts — one set of entries asserting "grep confirms zero tag usage" and "zero
matches for PublicAPI" while a block above them declared the same items complete. Both were written
from memory. One of them was wrong in a way that left the 1.0 API freeze completely unenforced.

Run everything from the repository root.

**Last full sweep:** 2026-09-30, after the 1.0 hardening pass. Expectations below describe the
code as it stands now; lines marked *(was …)* record what the same command returned before that
pass, because several of these claims had drifted.

---

## Telemetry

```bash
# Does the sync hedging path increment the counter?  (future-plans #55)
grep -n 'HedgingAttempts' src/Resilion/Hedging/HedgingStrategy.cs
# Expected: two hits, both TelemetryEmitter.Emit — the async launch loop and the sync loop. (was:
# one, so the sync path reported zero for every sequential sync hedge.)

# Which execution entry points start a span?  (future-plans #56)
grep -rn 'StartActivity' src/ --include='*.cs' | grep -v '/obj/'
# Expected: one hit, in Telemetry/StrategyActivity.cs — every span starts there.
grep -rn 'StrategyActivity.Start(' src/ --include='*.cs' | grep -v '/obj/' | grep -v 'Telemetry/StrategyActivity.cs'
# Expected 2026-12-30: 14 call sites across 7 files. (was: 10 across 5 — typed retry, typed
# circuit breaker and sync hedging emitted no spans at all.)
grep -c 'StrategyActivity.Start' src/Resilion/CircuitBreaker/CircuitBreakerTypedStrategy.cs
# Expected: 2 (async + sync). (was: 0.)

# Which span tag keys does the code actually set?  (future-plans #58)
grep -rhoE 'SetTag\([^,]+' src --include='*.cs' | sort -u
# Expected: "outcome", "strategy.name", ResilionTelemetry.OperationKeyTag and
# ResilionTelemetry.PipelineNameTag — all set in StrategyActivity. telemetry.md must document
# exactly this set.

# Do all counter increments go through the emitter, which adds both tags?  (retired #49, #45)
grep -rn 'ResilionTelemetry\.[A-Za-z]*\.Add(' src/ --include='*.cs' | grep -v '/obj/'
# Expected: no output — no strategy records a counter directly.
grep -rn 'TelemetryEmitter.Emit(' src/ --include='*.cs' | grep -v '/obj/' | grep -v 'Telemetry/'
# Expected 2026-12-30: 12 sites in 7 files (retry 1, circuit breaker 2, timeout 2, fallback 2,
# hedging 2, rate limiter 2, chaos 1).
grep -n 'PipelineNameTag\|OperationKeyTag' src/Resilion/Telemetry/TelemetryEmitter.cs
# Expected: both tags on each of the three recording paths — the two no-options overloads and the
# enriched TagList.

# Does hedging copy PipelineName to per-attempt contexts?  (future-plans #59)
grep -n 'PipelineName\|OperationKey\|Telemetry\|ContinueOnCapturedContext' src/Resilion/Hedging/HedgingStrategy.cs
# Expected: PipelineName, OperationKey, Telemetry and ContinueOnCapturedContext are all copied to
# the per-attempt contexts, on both the async and sync paths. (was: PipelineName was omitted, so every
# strategy nested inside hedging emitted a null pipeline.name tag.)
```

## Public API surface

```bash
# Are the tracking files in the format the analyzer consumes?  (future-plans #57)
grep -c '^Resilion\.' src/Resilion/PublicAPI.Unshipped.txt
# Shipped.txt is the released surface (through 1.0.1); Unshipped.txt holds only what was added
# since. Expected 2026-12-30: 27 (the #45 telemetry API).
grep -c '^Resilion\.' src/Resilion/PublicAPI.Shipped.txt      # expected 2026-12-30: 352
grep -cE '^(static )?(Resilion|Microsoft)\.' src/Resilion.Http/PublicAPI.Unshipped.txt
# Expected 2026-12-30: 34 (the #75 configuration classes and four handler overloads, and #74's
# HttpRoutingArgs and RouteAttempt).
# (was: Unshipped held 242 hand-written lines in a format the analyzer cannot parse, and
#  Shipped.txt held only comments — so RS0016 fired 742 times and RS0017 508 times.)
grep -vE '^(#nullable enable|((static|virtual|override|abstract|const) )?(Resilion|Microsoft\.Extensions\.DependencyInjection)\.)' src/*/PublicAPI.*.txt
# Expected: no output — every line is the header or an analyzer-format symbol. (Resilion.Http's
# IHttpClientBuilder extensions live in Microsoft.Extensions.DependencyInjection by convention.)

# Is anything enforced?
grep -rn 'TreatWarningsAsErrors\|WarningsAsErrors\|RS00' \
  --include='*.props' --include='*.csproj' --include='.editorconfig' .
# Expected: a WarningsAsErrors line in src/Directory.Build.props scoped to RS0016;RS0017.
dotnet build Resilion.sln -c Release --no-incremental 2>&1 | grep -oE 'warning RS[0-9]+' | sort | uniq -c
# Expected AFTER the fix: no output.

# Does the gate actually bite? This is the ONLY proof that matters.
dotnet build Resilion.sln -c Release -p:ContinuousIntegrationBuild=true --no-incremental
# Expected: exit 0. Then add a stray `public int Sentinel;` to any public class and re-run:
# must exit non-zero with `error RS0016`. Then delete a line from a PublicAPI file and re-run:
# must exit non-zero with `error RS0017`. Revert both.
```

## Packaging

```bash
# Is SourceLink / are symbols configured?  (future-plans #52)
grep -rn 'PublishRepositoryUrl\|EmbedUntrackedSources\|IncludeSymbols\|SymbolPackageFormat\|ContinuousIntegrationBuild\|SourceLink\|DebugType' \
  src/ .github/ --include='*.props' --include='*.csproj' --include='*.yml'
# Expected: hits in src/Directory.Build.props and .github/workflows/release-nuget.yml confirming
# SourceLink and symbols are configured.

# Do they actually end up in the package? Configuration alone proves nothing.
dotnet pack src/Resilion/Resilion.csproj -c Release -p:ContinuousIntegrationBuild=true -o "$TMPDIR/rpack"
ls "$TMPDIR/rpack"                                             # expect a .snupkg beside the .nupkg
unzip -p "$TMPDIR/rpack"/Resilion.*.nupkg Resilion.nuspec | grep -i repository
# expect: <repository type="git" url="https://github.com/FreakyAli/Resilion" commit="<sha>" />
strings src/Resilion/bin/Release/net8.0/Resilion.pdb | grep -m1 raw.githubusercontent
# expect a raw.githubusercontent.com/FreakyAli/Resilion/<sha>/... source map
unzip -l "$TMPDIR/rpack"/Resilion.*.snupkg | grep '\.pdb'      # expect lib/net8.0/Resilion.pdb

# How many packages does the release workflow expect?
grep -n 'dotnet pack\|COUNT\|PROJECTS' .github/workflows/release-nuget.yml
# Expected: one pack loop over a PROJECTS array, with EXPECTED_PACKAGE_COUNT derived from its
# length rather than hardcoded. The array must list every src package — as of 1.0.0: Resilion,
# Resilion.Extensions, Resilion.RateLimiting, Resilion.Http, Resilion.Chaos. A package missing
# from it is published by nobody and the count assert still passes, so check the array itself,
# not just the count.

# Version stamping
grep -n 'Version\|VersionPrefix' src/Directory.Build.props
grep -nE '^## \[' CHANGELOG.md
# The changelog's newest released section and the props version must not contradict each other.
```

## Correctness

```bash
# Is the timeout cancellation classification still token-read-based?  (future-plans #46)
grep -n 'WasCancelledByTimeout' src/Resilion/Timeout/TimeoutStrategy.cs
# Expected 2026-12-30: four call sites and a single-read definition, `=> slot.WasTimeout`. The cause
# is recorded by compare-and-swap in TimeoutSlot (future-plans #5 folded the CancellationCause type
# into it). (was: a two-read `linkedCts.IsCancellationRequested && !userToken.IsCancellationRequested`.)

# Can a late timer callback cancel a reused timeout?  (retired #5)
grep -n 'elapsed < _timeout\|TryReset\|ThreadStatic' src/Resilion/Timeout/TimeoutSlot.cs
# Expected 2026-12-30: the early-callback re-arm in OnTimer, TryReset in TryComplete, and the
# per-thread slot. TimeoutSlotTests.LateCallbackFromAnEarlierArming_DoesNotCancelTheNextOne fails
# without the first.

# Does a typed/result mismatch throw, or silently skip?  (future-plans #60)
grep -n 'WarnTypeMismatch\|throw TypeMismatch' src/Resilion/Internal/PipelineComponent.cs
# Expected 2026-12-30: no WarnTypeMismatch; four `throw TypeMismatch(...)` sites (async and sync,
# for both chain paths), sharing one InvalidOperationException factory.
#
# Reachability: a typed component must not be constructible into an untyped pipeline.
grep -n 'public PipelineBuilder AddPipeline\|public PipelineBuilder<TResult> AddPipeline' src/Resilion/PipelineBuilder.cs
# Expected: the untyped builder accepts only `Pipeline`. If a `Pipeline<T>` overload ever appears
# here, the mismatch path becomes reachable and the guard stops being defensive.

# Is WhenAny still called in a loop?  (retired #11 — accepted, see its retired row)
grep -n 'Task.WhenAny\|Task.WhenEach' src/Resilion/Hedging/HedgingStrategy.cs
# Expected 2026-12-30: WhenAny at :89, :90, :161, :396. No WhenEach (net8.0 target).
# :89-90 is the hedging-delay race and is correct as written — see the comment at :94-97.

# How many independent retry loops exist?  (retired #27)
grep -c 'for (var attempt = 0' src/Resilion/Retry/*.cs
# Expected 2026-11-30: RetryLoop.cs:2 (one async, one sync), RetryStrategy.cs:0. Anything in
# RetryStrategy.cs means a loop has been copied back in and the typed/untyped paths can drift.
```

## Claims made in the README and docs

```bash
# Is the synchronous-execution claim qualified?  (retired #61, #70, #9)
grep -rn 'Task.Run' src/ --include='*.cs' | grep -v /obj/
grep -rn 'WaitHandle.WaitOne' src/ --include='*.cs' | grep -v /obj/
# Expected 2026-12-30 — three Task.Run call sites (plus prose in Internal/SyncOverAsync.cs):
#   HedgingStrategy.cs:283,367     deliberate, escaping the SynchronizationContext for hedged
#                                  attempts; both pass a token; not a defect and not tracked
#   Internal/SyncOverAsync.cs:75   RunOnThreadPool — the one shared sync-over-async helper for
#                                  event handlers and async fallback factories, taken only under
#                                  a non-default TaskScheduler. No token, deliberately (retired #70)
# One WaitHandle.WaitOne site: Internal/SyncDelay.cs:29, the system-clock fast path of the one
# synchronous wait, used by retry and chaos latency. Any other TimeProvider gets a timer from it
# (retired #9). A WaitOne anywhere else is a sync delay that ignores the TimeProvider again.
grep -n 'sync-over-async\|No blocking calls\|true sync' README.md docs/comparison-with-polly.md
# Every hit must be accompanied by the documented limits (three, in README "Sync and Async"), or
# the claim is overbroad.

# Do the published benchmark numbers still match the code?
grep -n 'ns /' README.md
dotnet run -c Release --project benchmarks/Resilion.Benchmarks
# Any change that adds or removes an allocation on a benchmarked path invalidates these tables.
```

## Build configuration

```bash
# Is the strategy chain pre-composed?  (retired #4)
grep -n 'ExecuteChainAsync\|ExecuteChain<' src/Resilion/Internal/PipelineComponent.cs src/Resilion/PipelineBuilder.cs
grep -rn 'ChainTerminal =' src --include='*.cs' | grep -v '/obj/'
# Expected 2026-11-30: every PipelineComponent overrides ExecuteChain(Async). ChainTerminal is
# written only by PipelineComponent.Run(Async), ResilienceContext.Reset, the ExecuteOutcome(Async)
# entry points (to release it) and hedging's per-attempt copy. A write anywhere else breaks the
# invariant that a retry re-invoking "next" reaches the same callback.
# tests/Resilion.Tests/PrecomposedChainTests.cs pins the allocation and the edge cases.

# Target frameworks and lock primitive  (retired #54 — evaluated and rejected)
grep -n 'TargetFramework\|TargetFrameworks\|LangVersion' src/Directory.Build.props
grep -rn 'System.Threading.Lock\|NET9_0_OR_GREATER' src/ --include='*.cs' | grep -v '/obj/'
# Expected 2026-11-30: net8.0 (singular), 0 hits for Lock/NET9. A hit means someone multi-targeted
# without re-reading #54's numbers in benchmarks/results/README.md.

# Coverage tooling  (retired #47)
grep -n 'PackageReference.*\(coverlet\|CodeCoverage\)\|TestingPlatformDotnetTestSupport' tests/Directory.Build.props
# Expected 2026-12-31: TestingPlatformDotnetTestSupport and the Microsoft.Testing.Extensions.CodeCoverage
# 17.14.2 package (the MTP 1.x line), and no coverlet package. A comment mentioning coverlet does
# not match. CI's coverage job is in .github/workflows/test.yml.
python3 -c "import xml.dom.minidom as m; m.parse('tests/Directory.Build.props')"
# Expected: no output. A "--" inside an XML comment makes MSBuild drop the file without a parse
# error, and every test project then fails restore with an empty TargetFramework (retired #47).

# Test-dependency drift
grep -rn 'TimeProvider.Testing' tests/
# Expected: a single reference in tests/Directory.Build.props pinning 9.0.0 for every test
# project, and no per-project references. (was: 8.0.0 in Resilion.Tests and 9.0.0 in
# Resilion.Extensions.Tests, so the fake clock under test was not the same one everywhere.)

# Vulnerability disclosure policy  (future-plans #53)
ls SECURITY.md .github/SECURITY.md 2>&1
# Expected: SECURITY.md exists at the repository root; .github/SECURITY.md does not, and should
# not — GitHub reads either, and two copies drift.
```

## Self-consistency of `future-plans.md`

These are the checks behind CONTRIBUTING.md § Future-plans hygiene. All five must print nothing
except the counts.

```bash
# No duplicate section headings.
grep -n '^## ' docs/future-plans.md | sed 's/.*## //' | sort | uniq -d

# Matrix rows and entries are the same set. Strip the "## Retired items" appendix first —
# its rows deliberately have no entries, and including them is a false positive.
diff <(sed '/^## Retired items/,$d' docs/future-plans.md | grep -oE '^\| [0-9]+ \|' | tr -cd '0-9\n' | sort -n) \
     <(grep -oE '^### [0-9]+\.' docs/future-plans.md | tr -cd '0-9\n' | sort -n)

# No completion markers. Anchor to the front-matter field, not the bare word "Complete" —
# the file's own "How to read this file" section states the rule and would match itself.
grep -nE '^\*\*Status:\*\*.*Complete|✅' docs/future-plans.md

# No unverified assertions.
grep -niE 'grep (confirms|across)|confirmed via grep' docs/future-plans.md

# Every entry carries front-matter. All three counts must be equal.
echo "entries: $(grep -c '^### [0-9]' docs/future-plans.md)  \
status: $(grep -c '^\*\*Status:\*\*' docs/future-plans.md)  \
verified: $(grep -c '^\*\*Verified:\*\*' docs/future-plans.md)"
# Expected 2026-12-30: 0 / 0 / 0 — no open items. Since 1.0.0: #4, #5, #9, #11, #27, #45, #47, #48,
# #54, #63, #64, #65, #66, #67, #68, #69, #70, #71, #72, #73, #74, #75 retired; #72–#75 filed.

# No dangling item references anywhere in the docs. A reference resolves if it matches either an
# active entry or a row in the Retired items table — pointing at a retired number is legitimate.
RETIRED=$(sed -n '/^## Retired items/,$p' docs/future-plans.md | grep -oE '^\| [0-9]+ \|' | tr -cd '0-9\n')
for n in $(grep -rhoE '#[0-9]{1,2}' docs/*.md README.md benchmarks/results/README.md \
           | tr -d '#' | sort -un); do
  grep -q "^### $n\." docs/future-plans.md && continue
  echo "$RETIRED" | grep -qx "$n" && continue
  echo "dangling reference: #$n"
done
# Known acceptable output: "#1", from the prose "the #1 onboarding path" in future-plans #39.
# Any other number is a real dangling reference and must be fixed or removed.

# Every anchor into future-plans.md resolves. Hand-check each fragment against the heading list.
grep -rn 'future-plans.md#' docs/ README.md
grep -n '^### ' docs/future-plans.md
```

---

## Pre-PR checklist

Before opening a PR that touches `docs/future-plans.md`:

1. Run the five self-consistency checks above. All must pass.
2. For every claim you wrote or changed, run its command from this file and paste the output into
   the PR description.
3. Update the `**Verified:**` line of every entry you touched with today's date and the command you
   ran.
4. If you implemented an item, **delete it** — entry and matrix row — add a `## Retired items` row,
   and add the `CHANGELOG.md` entry. Do not mark it complete in place.
5. If you only partially closed an item, file the remainder under a **new** number and retire the
   old one. Do not leave a half-true entry.
6. Update the "Last full sweep" line at the top of this file if you re-ran everything.
