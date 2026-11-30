namespace Resilion.Chaos.Configuration;

/// <summary>A bindable description of <see cref="ChaosFaultStrategyOptions"/>.</summary>
/// <remarks>
/// <para>
/// Only the injection rate is bindable. Its default mirrors the options record exactly, so binding
/// nothing is identical to passing no options at all.
/// </para>
/// <para>
/// <c>Enabled</c> is absent on purpose. The production guard belongs in code as
/// <c>EnabledGenerator</c>; a bindable <c>Enabled = true</c> in a configuration file could switch
/// chaos on in production. To stop injecting without a deploy, bind <see cref="InjectionRate"/> to
/// <c>0</c>. An <c>Enabled</c> key in the bound section is ignored by the binder, not honoured.
/// </para>
/// <para>
/// <c>Fault</c> (an object reference) and the delegates — <c>EnabledGenerator</c>,
/// <c>InjectionRateGenerator</c>, <c>Randomizer</c>, <c>FaultGenerator</c>,
/// <c>OnFaultInjected</c> — are absent too: they cannot come from configuration. Layer them on
/// afterwards with a <c>with</c> expression, which needs no extra API. A fault strategy needs
/// <c>FaultGenerator</c> (or <c>Fault</c>), so the projection alone is not enough to add one:
/// </para>
/// <code>
/// services.Configure&lt;ChaosFaultStrategyConfiguration&gt;(config.GetSection("Chaos:Fault"));
/// services.AddResiliencePipeline&lt;ChaosFaultStrategyConfiguration&gt;("api", (b, c) =&gt;
///     b.AddChaosFault(c.ToOptions() with
///     {
///         EnabledGenerator = _ =&gt; !env.IsProduction(),
///         FaultGenerator = _ =&gt; new HttpRequestException("chaos"),
///     }));
/// </code>
/// </remarks>
public sealed class ChaosFaultStrategyConfiguration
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
    public ChaosFaultStrategyOptions ToOptions() => new() { InjectionRate = InjectionRate };
}
