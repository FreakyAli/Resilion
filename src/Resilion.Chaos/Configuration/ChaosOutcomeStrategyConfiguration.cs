namespace Resilion.Chaos.Configuration;

/// <summary>A bindable description of <see cref="ChaosOutcomeStrategyOptions{TResult}"/>.</summary>
/// <remarks>
/// <para>
/// Outcome options are always typed, so there is no non-generic projection. Only the injection
/// rate is bindable, and its default mirrors the options record exactly.
/// </para>
/// <para>
/// <c>Enabled</c> is absent on purpose. The production guard belongs in code as
/// <c>EnabledGenerator</c>; a bindable <c>Enabled = true</c> in a configuration file could switch
/// chaos on in production. To stop injecting without a deploy, bind <see cref="InjectionRate"/> to
/// <c>0</c>. An <c>Enabled</c> key in the bound section is ignored by the binder, not honoured.
/// </para>
/// <para>
/// <c>Outcome</c> (an <see cref="Outcome{TResult}"/>, which is not bindable) and the delegates —
/// <c>EnabledGenerator</c>, <c>InjectionRateGenerator</c>, <c>Randomizer</c>,
/// <c>OutcomeGenerator</c>, <c>OnOutcomeInjected</c> — are absent too. Layer them on afterwards
/// with a <c>with</c> expression. An outcome strategy needs <c>OutcomeGenerator</c> (or
/// <c>Outcome</c>), so the projection alone is not enough to add one.
/// </para>
/// </remarks>
public sealed class ChaosOutcomeStrategyConfiguration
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
    /// <typeparam name="TResult">The pipeline's result type.</typeparam>
    public ChaosOutcomeStrategyOptions<TResult> ToOptions<TResult>() => new() { InjectionRate = InjectionRate };
}
