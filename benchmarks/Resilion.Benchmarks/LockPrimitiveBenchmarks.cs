using System.Diagnostics;
using BenchmarkDotNet.Attributes;

namespace Resilion.Benchmarks;

/// <summary>
/// future-plans #54, condition (a): <c>lock(object)</c> against <c>System.Threading.Lock</c> on a
/// standalone copy of <c>SlidingWindow.RecordAndGetRatio</c>'s hot path, under 1–64 concurrent
/// callers. Does not reference the library, so it measures the primitive and nothing else.
/// </summary>
/// <remarks>
/// Run on net9.0 with the environment variable, not an MSBuild property, so BenchmarkDotNet's
/// child build sees it too: <c>BenchNet9=true dotnet run -c Release -f net9.0 --project
/// benchmarks/Resilion.Benchmarks -- --filter '*LockPrimitiveBenchmarks*' --job medium</c>. On
/// net8.0 only the Monitor arm exists.
/// Decision rule, fixed before measuring: proceed only if at Threads &gt;= 16 Lock is &gt;= 5%
/// faster with non-overlapping confidence intervals, AND at 1 and 4 threads it is not more than
/// 2% slower (a veto).
/// </remarks>
[MemoryDiagnoser]
public class LockPrimitiveBenchmarks
{
    private const int TotalOps = 64_000;

    [Params(1, 4, 16, 64)]
    public int Threads;

    private Workers _workers = null!;
    private MonitorWindow _monitor = null!;
    private Action _monitorWork = null!;
#if NET9_0_OR_GREATER
    private LockWindow _lockWindow = null!;
    private Action _lockWork = null!;
#endif

    [GlobalSetup]
    public void Setup()
    {
        _workers = new Workers(Threads);
        var perThread = TotalOps / Threads;

        _monitor = new MonitorWindow();
        _monitorWork = () =>
        {
            for (var i = 0; i < perThread; i++)
            {
                _monitor.RecordAndGetRatio((i & 7) == 0, out _);
            }
        };
#if NET9_0_OR_GREATER
        _lockWindow = new LockWindow();
        _lockWork = () =>
        {
            for (var i = 0; i < perThread; i++)
            {
                _lockWindow.RecordAndGetRatio((i & 7) == 0, out _);
            }
        };
#endif
    }

    [GlobalCleanup]
    public void Cleanup() => _workers.Dispose();

    [Benchmark(Baseline = true, OperationsPerInvoke = TotalOps)]
    public void Monitor() => _workers.Run(_monitorWork);

#if NET9_0_OR_GREATER
    [Benchmark(OperationsPerInvoke = TotalOps)]
    public void ThreadingLock() => _workers.Run(_lockWork);
#endif

    // ── Two copies of SlidingWindow's hot path, differing only in the lock ──

    private sealed class Bucket
    {
        public int Successes;
        public int Failures;
    }

    private abstract class WindowBase
    {
        protected const int BucketCount = 10;
        protected readonly Bucket[] Buckets = Enumerable.Range(0, BucketCount).Select(_ => new Bucket()).ToArray();
        protected readonly long BucketTicks = Stopwatch.Frequency * 6;   // 60s window / 10 buckets
        protected long StartTimestamp = Stopwatch.GetTimestamp();
        protected int Index;

        protected double RecordAndGetRatioUnlocked(bool isFailure, out int total)
        {
            var now = Stopwatch.GetTimestamp();
            if (now - StartTimestamp >= BucketTicks)
            {
                Index = (Index + 1) % BucketCount;
                Buckets[Index].Successes = 0;
                Buckets[Index].Failures = 0;
                StartTimestamp = now;
            }

            if (isFailure)
            {
                Buckets[Index].Failures++;
            }
            else
            {
                Buckets[Index].Successes++;
            }

            int s = 0, f = 0;
            for (var i = 0; i < BucketCount; i++)
            {
                s += Buckets[i].Successes;
                f += Buckets[i].Failures;
            }

            total = s + f;
            return total == 0 ? 0.0 : Math.Clamp((double)f / total, 0.0, 1.0);
        }
    }

    private sealed class MonitorWindow : WindowBase
    {
        private readonly object _gate = new();

        public double RecordAndGetRatio(bool isFailure, out int total)
        {
            lock (_gate)
            {
                return RecordAndGetRatioUnlocked(isFailure, out total);
            }
        }
    }

#if NET9_0_OR_GREATER
    private sealed class LockWindow : WindowBase
    {
        private readonly Lock _gate = new();

        public double RecordAndGetRatio(bool isFailure, out int total)
        {
            lock (_gate)
            {
                return RecordAndGetRatioUnlocked(isFailure, out total);
            }
        }
    }
#endif
}
