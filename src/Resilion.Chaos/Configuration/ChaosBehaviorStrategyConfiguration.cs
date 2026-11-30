namespace Resilion.Chaos.Configuration;

/// <summary>A bindable description of <see cref="ChaosBehaviorStrategyOptions"/>.</summary>
/// <remarks>
/// <para>
/// Only the injection rate is bindable, and its default mirrors the options record exactly. That
/// is the same position as the fault and outcome descriptions: the strategy's payload is a
/// delegate, and the rate is the knob an operator tunes per environment.
/// </para>
/// <para>
/// <c>Enabled</c> is absent on purpose. The production guard belongs in code as
/// <c>EnabledGenerator</c>; a bindable <c>Enabled = true</c> in a configuration file could switch
/// chaos on in production. To stop injecting without a deploy, bind <see cref="InjectionRate"/> to
/// <c>0</c>. An <c>Enabled</c> key in the bound section is ignored by the binder, not honoured.
/// </para>
/// <para>
/// The delegates — <c>EnabledGenerator</c>, <c>InjectionRateGenerator</c>, <c>Randomizer</c>,
/// <c>Behavior</c>, <c>OnBehaviorInjected</c> — are absent too: they cannot come from
/// configuration. Layer them on afterwards with a <c>with</c> expression. A behavior strategy
/// requires <c>Behavior</c>, so the projection alone is not enough to add one.
/// </para>
/// </remarks>
public sealed class ChaosBehaviorStrategyConfiguration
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

    /// <summary>Projects this description into options, leaving all delegates unset.</summary>
    public ChaosBehaviorStrategyOptions ToOptions() => new() { InjectionRate = InjectionRate };
}
