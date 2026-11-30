using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Resilion.Extensions.Tests;

/// <summary>
/// <c>RegisterPipeline</c> overloads whose factory receives an <see cref="IServiceProvider"/> —
/// future-plans #65.
/// </summary>
public class RegistryServiceProviderFactoryTests
{
    private sealed class Settings
    {
        public int MaxRetryAttempts { get; init; } = 2;

        public int Fallback { get; init; } = 7;
    }

    // ─── Through dependency injection ───────────────────────────────────────────────────────

    [Fact]
    public void RegisterPipeline_WithServiceProvider_ResolvesServicesAtBuild()
    {
        Settings? seen = null;
        var services = new ServiceCollection();
        services.AddSingleton(new Settings());
        services.ConfigureResiliencePipelineRegistry(r => r.RegisterPipeline("api", (b, sp) =>
        {
            seen = sp.GetRequiredService<Settings>();
            b.AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = seen.MaxRetryAttempts,
                Delay = RetryDelay.None,
            });
        }));
        using var provider = services.BuildServiceProvider();

        var pipeline = provider.GetRequiredService<IPipelineProvider<string>>().GetPipeline("api");

        Assert.Same(provider.GetRequiredService<Settings>(), seen);
        var attempts = 0;
        Assert.Throws<InvalidOperationException>(() => pipeline.Execute(_ =>
        {
            attempts++;
            throw new InvalidOperationException();
        }));
        Assert.Equal(3, attempts);
    }

    [Fact]
    public void RegisterPipeline_Typed_WithServiceProvider_ResolvesServicesAtBuild()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new Settings { Fallback = 99 });
        services.ConfigureResiliencePipelineRegistry(r => r.RegisterPipeline<int>("api", (b, sp) =>
            b.AddFallback(new FallbackStrategyOptions<int>
            {
                FallbackAction = sp.GetRequiredService<Settings>().Fallback,
            })));
        using var provider = services.BuildServiceProvider();

        var pipeline = provider.GetRequiredService<IPipelineProvider<string>>().GetPipeline<int>("api");

        Assert.Equal(99, pipeline.Execute(_ => throw new InvalidOperationException()));
    }

    [Fact]
    public void RegisterPipeline_WithServiceProvider_ReceivesTheRootProvider_EvenWhenResolvedFromAScope()
    {
        IServiceProvider? seen = null;
        IServiceProvider? seenTyped = null;
        var services = new ServiceCollection();
        services.ConfigureResiliencePipelineRegistry(r =>
        {
            r.RegisterPipeline("api", (b, sp) => { seen = sp; b.AddRetry(); });
            r.RegisterPipeline<int>("api", (b, sp) => { seenTyped = sp; b.AddRetry(); });
        });
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var registry = scope.ServiceProvider.GetRequiredService<ResiliencePipelineRegistry<string>>();
        registry.GetPipeline("api");
        registry.GetPipeline<int>("api");

        var root = provider.GetRequiredService<IServiceProvider>();
        Assert.Same(root, seen);
        Assert.Same(root, seenTyped);
        Assert.NotSame(scope.ServiceProvider, seen);
    }

    [Fact]
    public void RegisterPipeline_WithServiceProvider_RunsAgainOnRebuild()
    {
        var builds = 0;
        var services = new ServiceCollection();
        services.ConfigureResiliencePipelineRegistry(r => r.RegisterPipeline<int>("api", (b, sp) =>
        {
            Assert.NotNull(sp);
            builds++;
            b.AddRetry();
        }));
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<ResiliencePipelineRegistry<string>>();

        var first = registry.GetPipeline<int>("api");
        Assert.True(registry.InvalidatePipeline<int>("api"));
        var second = registry.GetPipeline<int>("api");

        Assert.NotSame(first, second);
        Assert.Equal(2, builds);
    }

    [Fact]
    public void RegisterPipeline_WithServiceProvider_DuplicateKey_Throws()
    {
        var services = new ServiceCollection();
        services.ConfigureResiliencePipelineRegistry(r =>
        {
            r.RegisterPipeline("api", b => b.AddRetry());
            Assert.Throws<ArgumentException>(() => r.RegisterPipeline("api", (b, _) => b.AddRetry()));

            r.RegisterPipeline<int>("api", b => b.AddRetry());
            Assert.Throws<ArgumentException>(() => r.RegisterPipeline<int>("api", (b, _) => b.AddRetry()));
        });
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<ResiliencePipelineRegistry<string>>());
    }

    // ─── Without a provider ─────────────────────────────────────────────────────────────────

    [Fact]
    public void RegisterPipeline_WithServiceProvider_OnRegistryWithoutProvider_ThrowsAtRegistration()
    {
        using var registry = new ResiliencePipelineRegistry<string>();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            registry.RegisterPipeline("api", (b, _) => b.AddRetry()));
        Assert.Contains("'api'", ex.Message);
        Assert.Contains("no service provider", ex.Message);

        // Nothing was registered: the key is still free.
        Assert.False(registry.TryGetPipeline("api", out _));
        registry.RegisterPipeline("api", b => b.AddRetry());
        Assert.NotNull(registry.GetPipeline("api"));
    }

    [Fact]
    public void RegisterPipeline_Typed_WithServiceProvider_OnRegistryWithoutProvider_ThrowsAtRegistration()
    {
        using var registry = new ResiliencePipelineRegistry<string>();

        var ex = Assert.Throws<InvalidOperationException>(() =>
            registry.RegisterPipeline<int>("api", (b, _) => b.AddRetry()));
        Assert.Contains("no service provider", ex.Message);

        Assert.False(registry.TryGetPipeline<int>("api", out _));
        registry.RegisterPipeline<int>("api", b => b.AddRetry());
        Assert.NotNull(registry.GetPipeline<int>("api"));
    }

    [Fact]
    public void RegisterPipeline_WithServiceProvider_NullConfigure_ThrowsArgumentNull()
    {
        // Argument validation comes first, with or without a provider.
        using var registry = new ResiliencePipelineRegistry<string>();

        Assert.Throws<ArgumentNullException>(() =>
            registry.RegisterPipeline("api", (Action<PipelineBuilder, IServiceProvider>)null!));
        Assert.Throws<ArgumentNullException>(() =>
            registry.RegisterPipeline<int>("api", (Action<PipelineBuilder<int>, IServiceProvider>)null!));
    }

    [Fact]
    public void InternalConstructor_WithProvider_HandsItToFactories()
    {
        var services = new ServiceCollection().AddSingleton(new Settings()).BuildServiceProvider();
        using var registry = new ResiliencePipelineRegistry<string>(services, TimeProvider.System);
        Settings? seen = null;
        registry.RegisterPipeline("api", (b, sp) => { seen = sp.GetRequiredService<Settings>(); b.AddRetry(); });

        registry.GetPipeline("api");

        Assert.Same(services.GetRequiredService<Settings>(), seen);
    }
}
