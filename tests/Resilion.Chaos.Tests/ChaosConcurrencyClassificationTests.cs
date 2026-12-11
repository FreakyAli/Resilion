using Resilion.Chaos;
using Xunit;

namespace Resilion.Chaos.Tests;

/// <summary>
/// The chaos strategies invoke their callback at most once, so they must not make a pipeline
/// report overlapping attempts (future-plans #73) — otherwise adding chaos to an HTTP pipeline
/// would silently turn off eager response disposal.
/// </summary>
public class ChaosConcurrencyClassificationTests
{
    [Fact]
    public void AllFourChaosStrategies_AreSequential()
    {
        var untyped = Pipeline.Create(b => b
            .AddChaosFault(new ChaosFaultStrategyOptions { InjectionRate = 0, FaultGenerator = _ => new InvalidOperationException() })
            .AddChaosLatency(new ChaosLatencyStrategyOptions { InjectionRate = 0, Latency = TimeSpan.Zero })
            .AddChaosBehavior(new ChaosBehaviorStrategyOptions { InjectionRate = 0, Behavior = _ => default }));
        var typed = Pipeline.Create<string>(b => b
            .AddChaosOutcome(new ChaosOutcomeStrategyOptions<string>
            {
                InjectionRate = 0,
                OutcomeGenerator = _ => Outcome<string>.FromResult("x"),
            }));

        Assert.False(untyped.MayRunAttemptsConcurrently);
        Assert.False(typed.MayRunAttemptsConcurrently);
    }
}
