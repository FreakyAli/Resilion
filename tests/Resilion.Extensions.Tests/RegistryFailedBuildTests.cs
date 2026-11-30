using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Resilion.Extensions.Tests;

/// <summary>
/// A failed pipeline build is remembered for a short delay, then retried — future-plans #67.
/// </summary>
public class RegistryFailedBuildTests
{
    private static readonly TimeSpan Delay = ResiliencePipelineRegistry<string>.FailedBuildRetryDelay;

    private static ResiliencePipelineRegistry<string> CreateRegistry(FakeTimeProvider time)
        => new(services: null, time);

    /// <summary>A named frame, so a test can find it in a rethrown exception's stack trace.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFromFactory(int build)
        => throw new InvalidOperationException($"build {build} failed");

    [Fact]
    public void Delay_IsOneSecond()
        => Assert.Equal(TimeSpan.FromSeconds(1), Delay);

    // ─── Within the delay ───────────────────────────────────────────────────────────────────

    [Fact]
    public void FailedBuild_WithinDelay_RethrowsSameExceptionWithoutRerunningFactory()
    {
        var time = new FakeTimeProvider();
        using var registry = CreateRegistry(time);
        var builds = 0;
        registry.RegisterPipeline("api", _ => ThrowFromFactory(++builds));

        var first = Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));
        time.Advance(Delay - TimeSpan.FromTicks(1));
        var second = Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));

        Assert.Same(first, second);
        Assert.Equal(1, builds);

        // Rethrown through ExceptionDispatchInfo: the original build's frame is still there.
        Assert.Contains(nameof(ThrowFromFactory), second.StackTrace);
    }

    [Fact]
    public void FailedBuild_Typed_WithinDelay_RethrowsSameExceptionWithoutRerunningFactory()
    {
        var time = new FakeTimeProvider();
        using var registry = CreateRegistry(time);
        var builds = 0;
        registry.RegisterPipeline<int>("api", _ => ThrowFromFactory(++builds));

        var first = Assert.Throws<InvalidOperationException>(() => registry.GetPipeline<int>("api"));
        time.Advance(Delay - TimeSpan.FromTicks(1));
        var second = Assert.Throws<InvalidOperationException>(() => registry.GetPipeline<int>("api"));

        Assert.Same(first, second);
        Assert.Equal(1, builds);
        Assert.Contains(nameof(ThrowFromFactory), second.StackTrace);
    }

    // ─── After the delay ────────────────────────────────────────────────────────────────────

    [Fact]
    public void FailedBuild_AfterDelay_RerunsFactory_AndCachesTheSuccess()
    {
        var time = new FakeTimeProvider();
        using var registry = CreateRegistry(time);
        var builds = 0;
        registry.RegisterPipeline("api", b =>
        {
            if (++builds == 1)
            {
                ThrowFromFactory(builds);
            }

            b.AddRetry();
        });

        Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));

        time.Advance(Delay);
        var pipeline = registry.GetPipeline("api");

        Assert.Equal(2, builds);
        Assert.Same(pipeline, registry.GetPipeline("api"));
        Assert.Equal(2, builds);
    }

    [Fact]
    public void FailedBuild_Typed_AfterDelay_RerunsFactory_AndCachesTheSuccess()
    {
        var time = new FakeTimeProvider();
        using var registry = CreateRegistry(time);
        var builds = 0;
        registry.RegisterPipeline<int>("api", b =>
        {
            if (++builds == 1)
            {
                ThrowFromFactory(builds);
            }

            b.AddFallback(new FallbackStrategyOptions<int> { FallbackAction = 42 });
        });

        Assert.Throws<InvalidOperationException>(() => registry.GetPipeline<int>("api"));

        time.Advance(Delay);
        var pipeline = registry.GetPipeline<int>("api");

        Assert.Equal(2, builds);
        Assert.Same(pipeline, registry.GetPipeline<int>("api"));
        Assert.Equal(42, pipeline.Execute(_ => throw new InvalidOperationException()));
    }

    [Fact]
    public void AlwaysThrowingFactory_RunsOncePerDelay_NotOncePerCall()
    {
        var time = new FakeTimeProvider();
        using var registry = CreateRegistry(time);
        var builds = 0;
        registry.RegisterPipeline("api", _ => ThrowFromFactory(++builds));

        for (var i = 0; i < 50; i++)
        {
            Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));
        }

        Assert.Equal(1, builds);

        time.Advance(Delay);
        var retried = Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));
        Assert.Equal("build 2 failed", retried.Message);

        // The new failure starts a new delay.
        for (var i = 0; i < 50; i++)
        {
            Assert.Same(retried, Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api")));
        }

        Assert.Equal(2, builds);
    }

    // ─── Invalidation ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void InvalidatePipeline_ClearsARememberedFailureImmediately()
    {
        var time = new FakeTimeProvider();
        using var registry = CreateRegistry(time);
        var builds = 0;
        var replaced = 0;
        registry.OnPipelineReplaced = _ => replaced++;
        registry.RegisterPipeline("api", b =>
        {
            if (++builds == 1)
            {
                ThrowFromFactory(builds);
            }

            b.AddRetry();
        });

        Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));

        Assert.True(registry.InvalidatePipeline("api"));   // a remembered failure counts as cached
        Assert.Equal(0, replaced);                          // but no pipeline was replaced

        Assert.NotNull(registry.GetPipeline("api"));        // no clock advance needed
        Assert.Equal(2, builds);
    }

    [Fact]
    public void InvalidatePipeline_Typed_ClearsARememberedFailureImmediately()
    {
        var time = new FakeTimeProvider();
        using var registry = CreateRegistry(time);
        var builds = 0;
        var replaced = 0;
        registry.OnPipelineReplaced = _ => replaced++;
        registry.RegisterPipeline<int>("api", b =>
        {
            if (++builds == 1)
            {
                ThrowFromFactory(builds);
            }

            b.AddFallback(new FallbackStrategyOptions<int> { FallbackAction = 1 });
        });

        Assert.Throws<InvalidOperationException>(() => registry.GetPipeline<int>("api"));

        Assert.True(registry.InvalidatePipeline<int>("api"));
        Assert.Equal(0, replaced);

        Assert.NotNull(registry.GetPipeline<int>("api"));
        Assert.Equal(2, builds);
    }

    // ─── Concurrency ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Async_ConcurrentFirstResolve_BuildsOnce()
    {
        using var registry = CreateRegistry(new FakeTimeProvider());
        using var release = new ManualResetEventSlim();
        var builds = 0;
        registry.RegisterPipeline("api", b =>
        {
            Interlocked.Increment(ref builds);
            release.Wait(TimeSpan.FromSeconds(10));
            b.AddRetry();
        });

        var results = await ResolveConcurrently(() => registry.GetPipeline("api"), release);

        Assert.Equal(1, builds);
        Assert.All(results, p => Assert.Same(results[0], p));
    }

    [Fact]
    public async Task Async_Typed_ConcurrentFirstResolve_BuildsOnce()
    {
        using var registry = CreateRegistry(new FakeTimeProvider());
        using var release = new ManualResetEventSlim();
        var builds = 0;
        registry.RegisterPipeline<int>("api", b =>
        {
            Interlocked.Increment(ref builds);
            release.Wait(TimeSpan.FromSeconds(10));
            b.AddFallback(new FallbackStrategyOptions<int> { FallbackAction = 1 });
        });

        var results = await ResolveConcurrently(() => registry.GetPipeline<int>("api"), release);

        Assert.Equal(1, builds);
        Assert.All(results, p => Assert.Same(results[0], p));
    }

    [Fact]
    public async Task Async_ConcurrentFirstResolve_ThatFails_BuildsOnce_AndAllSeeTheSameException()
    {
        using var registry = CreateRegistry(new FakeTimeProvider());
        using var release = new ManualResetEventSlim();
        var builds = 0;
        registry.RegisterPipeline("api", _ =>
        {
            var build = Interlocked.Increment(ref builds);
            release.Wait(TimeSpan.FromSeconds(10));
            ThrowFromFactory(build);
        });

        var results = await ResolveConcurrently(
            () => Record.Exception(() => registry.GetPipeline("api")),
            release);

        Assert.Equal(1, builds);
        Assert.All(results, ex => Assert.Same(results[0], ex));
        Assert.IsType<InvalidOperationException>(results[0]);
    }

    /// <summary>
    /// Starts several resolvers, gives them time to pile up on the build in progress, then lets
    /// the build finish.
    /// </summary>
    private static async Task<T[]> ResolveConcurrently<T>(Func<T> resolve, ManualResetEventSlim release)
    {
        using var start = new Barrier(8);
        var tasks = Enumerable.Range(0, 8)
            .Select(_ => Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait();
                    return resolve();
                },
                TaskCreationOptions.LongRunning))
            .ToArray();

        await Task.Delay(TimeSpan.FromMilliseconds(200));
        release.Set();

        return await Task.WhenAll(tasks);
    }

    // ─── Edge cases ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void FactoryResolvingItsOwnPipeline_ThrowsInsteadOfRecursing()
    {
        using var registry = CreateRegistry(new FakeTimeProvider());
        registry.RegisterPipeline("api", _ => registry.GetPipeline("api"));

        var ex = Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));
        Assert.Contains("resolve the pipeline it is building", ex.Message);
    }

    [Fact]
    public void DependencyInjection_UsesTheContainersTimeProvider()
    {
        var time = new FakeTimeProvider();
        var builds = 0;
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddResiliencePipeline("api", b =>
        {
            if (++builds == 1)
            {
                ThrowFromFactory(builds);
            }

            b.AddRetry();
        });
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<ResiliencePipelineRegistry<string>>();

        Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));
        Assert.Throws<InvalidOperationException>(() => registry.GetPipeline("api"));
        Assert.Equal(1, builds);

        time.Advance(Delay);
        Assert.NotNull(registry.GetPipeline("api"));
        Assert.Equal(2, builds);
    }
}
