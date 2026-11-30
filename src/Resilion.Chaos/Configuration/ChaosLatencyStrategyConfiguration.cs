namespace Resilion.Chaos.Configuration;

/// <summary>A bindable description of <see cref="ChaosLatencyStrategyOptions"/>.</summary>
/// <remarks>
/// <para>
/// Defaults mirror the options record exactly, so binding nothing is identical to passing no
/// options at all. Unlike the fault, outcome and behavior descriptions, this projection is
/// complete on its own: a latency strategy needs no delegate to be added.
/// </para>
/// <para>
/// <c>Enabled</c> is absent on purpose. The production guard belongs in code as
/// <c>EnabledGenerator</c>; a bindable <c>Enabled = true</c> in a configuration file could switch
/// chaos on in production. To stop injecting without a deploy, bind <see cref="InjectionRate"/> to
/// <c>0</c>. An <c>Enabled</c> key in the bound section is ignored by the binder, not honoured.
/// </para>
/// <para>
/// The delegates — <c>EnabledGenerator</c>, <c>InjectionRateGenerator</c>, <c>Randomizer</c>,
/// <c>LatencyGenerator</c>, <c>OnLatencyInjected</c> — are absent too: they cannot come from
/// configuration. Layer them on afterwards with a <c>with</c> expression.
/// </para>
/// </remarks>
public sealed class ChaosLatencyStrategyConfiguration
{
    /// <summary>
    /// Gets or sets the probability of injecting, from 0.0 (never) to 1.0 (always). Defaults to
    /// <c>0.001</c>.
    /// </summary>
    /// <remarks>
    /// Not validated here: an out-of-range value is rejected by the options' own validation when
    /// the strategy is added.
    /// </remarks>
    public double InjectionRate { get; set; } = 0.001;

    /// <summary>Gets or sets the delay to inject. Defaults to 30 seconds.</summary>
    /// <remarks>
    /// Not validated here: a negative value is rejected by the options' own validation when the
    /// strategy is added.
    /// </remarks>
    public TimeSpan Latency { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Projects this description into options, leaving all delegates unset.</summary>
    public ChaosLatencyStrategyOptions ToOptions() => new()
    {
        InjectionRate = InjectionRate,
        Latency = Latency,
    };
}
