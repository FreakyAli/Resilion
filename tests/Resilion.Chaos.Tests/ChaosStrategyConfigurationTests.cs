using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Resilion.Chaos.Configuration;
using Resilion.Extensions;
using Xunit;

namespace Resilion.Chaos.Tests;

/// <summary>
/// Binding nothing must be identical to passing no options. Drift here is a silent behaviour
/// change — future-plans #68.
/// </summary>
public class ChaosStrategyConfigurationDefaultsTests
{
    [Fact]
    public void Fault_DefaultsMatchTheOptionsRecord()
        => Assert.Equal(
            new ChaosFaultStrategyOptions().InjectionRate,
            new ChaosFaultStrategyConfiguration().ToOptions().InjectionRate);

    [Fact]
    public void Outcome_DefaultsMatchTheOptionsRecord()
        => Assert.Equal(
            new ChaosOutcomeStrategyOptions<string>().InjectionRate,
            new ChaosOutcomeStrategyConfiguration().ToOptions<string>().InjectionRate);

    [Fact]
    public void Latency_DefaultsMatchTheOptionsRecord()
    {
        var fromConfig = new ChaosLatencyStrategyConfiguration().ToOptions();
        var fromRecord = new ChaosLatencyStrategyOptions();

        Assert.Equal(fromRecord.InjectionRate, fromConfig.InjectionRate);
        Assert.Equal(fromRecord.Latency, fromConfig.Latency);
    }

    [Fact]
    public void Behavior_DefaultsMatchTheOptionsRecord()
        => Assert.Equal(
            new ChaosBehaviorStrategyOptions().InjectionRate,
            new ChaosBehaviorStrategyConfiguration().ToOptions().InjectionRate);

    [Fact]
    public void ToOptions_LeavesEnabledAtTheRecordDefault()
    {
        // Enabled is deliberately not bindable; the projection must not invent a value for it.
        Assert.Equal(new ChaosFaultStrategyOptions().Enabled, new ChaosFaultStrategyConfiguration().ToOptions().Enabled);
        Assert.Equal(new ChaosOutcomeStrategyOptions<string>().Enabled, new ChaosOutcomeStrategyConfiguration().ToOptions<string>().Enabled);
        Assert.Equal(new ChaosLatencyStrategyOptions().Enabled, new ChaosLatencyStrategyConfiguration().ToOptions().Enabled);
        Assert.Equal(new ChaosBehaviorStrategyOptions().Enabled, new ChaosBehaviorStrategyConfiguration().ToOptions().Enabled);
    }

    [Fact]
    public void ToOptions_LeavesDelegatesAndObjectsUnset()
    {
        var fault = new ChaosFaultStrategyConfiguration().ToOptions();
        Assert.Null(fault.EnabledGenerator);
        Assert.Null(fault.InjectionRateGenerator);
        Assert.Null(fault.Randomizer);
        Assert.Null(fault.Fault);
        Assert.Null(fault.FaultGenerator);
        Assert.Null(fault.OnFaultInjected);

        var outcome = new ChaosOutcomeStrategyConfiguration().ToOptions<string>();
        Assert.Null(outcome.EnabledGenerator);
        Assert.Null(outcome.InjectionRateGenerator);
        Assert.Null(outcome.Randomizer);
        Assert.Null(outcome.Outcome);
        Assert.Null(outcome.OutcomeGenerator);
        Assert.Null(outcome.OnOutcomeInjected);

        var latency = new ChaosLatencyStrategyConfiguration().ToOptions();
        Assert.Null(latency.EnabledGenerator);
        Assert.Null(latency.InjectionRateGenerator);
        Assert.Null(latency.Randomizer);
        Assert.Null(latency.LatencyGenerator);
        Assert.Null(latency.OnLatencyInjected);

        var behavior = new ChaosBehaviorStrategyConfiguration().ToOptions();
        Assert.Null(behavior.EnabledGenerator);
        Assert.Null(behavior.InjectionRateGenerator);
        Assert.Null(behavior.Randomizer);
        Assert.Null(behavior.Behavior);
        Assert.Null(behavior.OnBehaviorInjected);
    }

    [Theory]
    [InlineData(typeof(ChaosFaultStrategyConfiguration))]
    [InlineData(typeof(ChaosOutcomeStrategyConfiguration))]
    [InlineData(typeof(ChaosLatencyStrategyConfiguration))]
    [InlineData(typeof(ChaosBehaviorStrategyConfiguration))]
    public void NoKillSwitch_IsBindable(Type dto)
    {
        // The production guard is EnabledGenerator, in code. A bindable Enabled would let a
        // config file switch chaos on in production.
        Assert.Null(dto.GetProperty("Enabled"));
        Assert.Null(dto.GetProperty("EnabledGenerator"));
    }
}

/// <summary>Projection of every bound property.</summary>
public class ChaosStrategyConfigurationMappingTests
{
    [Fact]
    public void Fault_ToOptions_MapsInjectionRate()
        => Assert.Equal(0.25, new ChaosFaultStrategyConfiguration { InjectionRate = 0.25 }.ToOptions().InjectionRate);

    [Fact]
    public void Outcome_ToOptions_MapsInjectionRate()
        => Assert.Equal(0.25, new ChaosOutcomeStrategyConfiguration { InjectionRate = 0.25 }.ToOptions<int>().InjectionRate);

    [Fact]
    public void Latency_ToOptions_MapsEveryProperty()
    {
        var options = new ChaosLatencyStrategyConfiguration
        {
            InjectionRate = 0.25,
            Latency = TimeSpan.FromMilliseconds(750),
        }.ToOptions();

        Assert.Equal(0.25, options.InjectionRate);
        Assert.Equal(TimeSpan.FromMilliseconds(750), options.Latency);
    }

    [Fact]
    public void Behavior_ToOptions_MapsInjectionRate()
        => Assert.Equal(0.25, new ChaosBehaviorStrategyConfiguration { InjectionRate = 0.25 }.ToOptions().InjectionRate);

    [Fact]
    public void ToOptions_ReturnsAFreshInstanceEachCall()
    {
        // Records compare by value, so check reference identity: a later `with` on one projection
        // must not be able to reach another.
        var dto = new ChaosLatencyStrategyConfiguration();

        Assert.NotSame(dto.ToOptions(), dto.ToOptions());
    }
}

/// <summary>Binding from a real <see cref="IConfiguration"/>, and composing with delegates.</summary>
public class ChaosStrategyConfigurationBindingTests
{
    private static IConfigurationRoot Config(params (string Key, string Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value))
            .Build();

    [Fact]
    public void Fault_BindsInjectionRate()
    {
        var bound = Config(("Chaos:Fault:InjectionRate", "0.05"))
            .GetSection("Chaos:Fault").Get<ChaosFaultStrategyConfiguration>();

        Assert.NotNull(bound);
        Assert.Equal(0.05, bound.InjectionRate);
    }

    [Fact]
    public void Outcome_BindsInjectionRate()
    {
        var bound = new ChaosOutcomeStrategyConfiguration();
        Config(("Chaos:Outcome:InjectionRate", "0.5")).GetSection("Chaos:Outcome").Bind(bound);

        Assert.Equal(0.5, bound.InjectionRate);
    }

    [Fact]
    public void Latency_BindsEveryProperty_IncludingTimeSpanStrings()
    {
        var bound = new ChaosLatencyStrategyConfiguration();
        Config(
            ("Chaos:Latency:InjectionRate", "0.1"),
            ("Chaos:Latency:Latency", "00:00:02.500"))
            .GetSection("Chaos:Latency").Bind(bound);

        Assert.Equal(0.1, bound.InjectionRate);
        Assert.Equal(TimeSpan.FromMilliseconds(2500), bound.Latency);
    }

    [Fact]
    public void Behavior_BindsInjectionRate()
    {
        var bound = new ChaosBehaviorStrategyConfiguration();
        Config(("Chaos:Behavior:InjectionRate", "1")).GetSection("Chaos:Behavior").Bind(bound);

        Assert.Equal(1.0, bound.InjectionRate);
    }

    [Fact]
    public void EmptySection_LeavesDefaults()
    {
        var bound = new ChaosLatencyStrategyConfiguration();
        Config().GetSection("Chaos:Latency").Bind(bound);

        Assert.Equal(new ChaosLatencyStrategyOptions().InjectionRate, bound.InjectionRate);
        Assert.Equal(new ChaosLatencyStrategyOptions().Latency, bound.Latency);
    }

    [Fact]
    public void EnabledKey_IsIgnored_NotHonoured()
    {
        // Pins the documented contract: "Enabled": false in a file does NOT turn chaos off — the
        // binder drops unknown keys silently. The configurable off-switch is InjectionRate = 0.
        var bound = new ChaosFaultStrategyConfiguration();
        Config(("Enabled", "false"), ("InjectionRate", "0.2")).Bind(bound);

        var options = bound.ToOptions();
        Assert.True(options.Enabled);
        Assert.Equal(0.2, options.InjectionRate);
    }

    [Fact]
    public async Task Async_BoundRateZero_NeverInjects()
    {
        // The off-switch an operator flips in config during an incident.
        var bound = new ChaosFaultStrategyConfiguration();
        Config(("InjectionRate", "0")).Bind(bound);

        var pipeline = Pipeline.Create(b => b.AddChaosFault(bound.ToOptions() with
        {
            Randomizer = () => 0.0,
            FaultGenerator = _ => new InvalidOperationException("injected"),
        }));

        Assert.Equal("real", await pipeline.ExecuteAsync(ct => new ValueTask<string>("real")));
    }

    [Fact]
    public async Task Async_Fault_WithExpression_LayersDelegatesOntoBoundOptions()
    {
        // Configuration carries the rate, code carries the guard and the payload.
        var bound = new ChaosFaultStrategyConfiguration();
        Config(("InjectionRate", "1")).Bind(bound);

        var guardCalls = 0;
        var pipeline = Pipeline.Create(b => b.AddChaosFault(bound.ToOptions() with
        {
            EnabledGenerator = _ => { guardCalls++; return true; },
            Randomizer = () => 0.0,
            FaultGenerator = _ => new InvalidOperationException("injected"),
        }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await pipeline.ExecuteAsync(ct => new ValueTask<string>("real")));
        Assert.Equal("injected", ex.Message);
        Assert.Equal(1, guardCalls);
    }

    [Fact]
    public async Task Async_Fault_EnabledGeneratorFalse_OverridesABoundRateOfOne()
    {
        // The production guard stays in code and wins over anything the file says.
        var bound = new ChaosFaultStrategyConfiguration();
        Config(("InjectionRate", "1")).Bind(bound);

        var pipeline = Pipeline.Create(b => b.AddChaosFault(bound.ToOptions() with
        {
            EnabledGenerator = _ => false,
            Randomizer = () => 0.0,
            FaultGenerator = _ => new InvalidOperationException("injected"),
        }));

        Assert.Equal("real", await pipeline.ExecuteAsync(ct => new ValueTask<string>("real")));
    }

    [Fact]
    public async Task Async_Outcome_WithExpression_LayersDelegatesOntoBoundOptions()
    {
        var bound = new ChaosOutcomeStrategyConfiguration();
        Config(("InjectionRate", "1")).Bind(bound);

        var pipeline = Pipeline.Create<string>(b => b.AddChaosOutcome(bound.ToOptions<string>() with
        {
            Randomizer = () => 0.0,
            OutcomeGenerator = _ => Outcome<string>.FromResult("chaos"),
        }));

        Assert.Equal("chaos", await pipeline.ExecuteAsync(ct => new ValueTask<string>("real")));
    }

    [Fact]
    public async Task Async_Latency_BoundOptions_DriveARealPipeline_WithoutAnyDelegate()
    {
        // The one projection that is complete on its own: no delegate is required to add it.
        var bound = new ChaosLatencyStrategyConfiguration();
        Config(("InjectionRate", "1"), ("Latency", "00:00:00")).Bind(bound);

        var pipeline = Pipeline.Create(b => b.AddChaosLatency(bound.ToOptions()));

        Assert.Equal("real", await pipeline.ExecuteAsync(ct => new ValueTask<string>("real")));
    }

    [Fact]
    public async Task Async_Behavior_WithExpression_LayersDelegatesOntoBoundOptions()
    {
        var bound = new ChaosBehaviorStrategyConfiguration();
        Config(("InjectionRate", "1")).Bind(bound);

        var ran = 0;
        var pipeline = Pipeline.Create(b => b.AddChaosBehavior(bound.ToOptions() with
        {
            Randomizer = () => 0.0,
            Behavior = _ => { ran++; return default; },
        }));

        Assert.Equal("real", await pipeline.ExecuteAsync(ct => new ValueTask<string>("real")));
        Assert.Equal(1, ran);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("-0.1")]
    [InlineData("NaN")]
    public void InvalidRate_IsRejectedByTheRecordsOwnValidation(string rate)
    {
        // The DTO does not re-implement validation; the options record still owns it, at Add*.
        var bound = new ChaosFaultStrategyConfiguration();
        Config(("InjectionRate", rate)).Bind(bound);

        var options = bound.ToOptions() with { FaultGenerator = _ => new InvalidOperationException() };

        Assert.Throws<InvalidOperationException>(() => Pipeline.Create(b => b.AddChaosFault(options)));
    }

    [Fact]
    public void NegativeLatency_IsRejectedByTheRecordsOwnValidation()
    {
        var options = new ChaosLatencyStrategyConfiguration { Latency = TimeSpan.FromSeconds(-1) }.ToOptions();

        Assert.Throws<InvalidOperationException>(() => Pipeline.Create(b => b.AddChaosLatency(options)));
    }

    [Fact]
    public async Task Async_ConfigurationReload_ChangesTheInjectionRate()
    {
        // #68 composes with #41: the rate follows the file without a rebuild of the app.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Chaos:Fault:InjectionRate"] = "0" })
            .Build();

        var services = new ServiceCollection();
        services.Configure<ChaosFaultStrategyConfiguration>(config.GetSection("Chaos:Fault"));
        services.AddResiliencePipeline<ChaosFaultStrategyConfiguration>("api", (b, c) =>
            b.AddChaosFault(c.ToOptions() with
            {
                Randomizer = () => 0.0,
                FaultGenerator = _ => new InvalidOperationException("injected"),
            }));

        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<ResiliencePipelineRegistry<string>>();

        Assert.Equal("real", await registry.GetPipeline("api").ExecuteAsync(ct => new ValueTask<string>("real")));

        config["Chaos:Fault:InjectionRate"] = "1";
        config.Reload();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await registry.GetPipeline("api").ExecuteAsync(ct => new ValueTask<string>("real")));
    }
}
