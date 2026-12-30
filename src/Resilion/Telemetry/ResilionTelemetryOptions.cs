namespace Resilion;

/// <summary>
/// Per-pipeline telemetry configuration: custom metric tags, raw event listeners and severity
/// overrides. Assign to <see cref="PipelineBuilderBase.TelemetryOptions"/>.
/// </summary>
/// <remarks>
/// <para>
/// The options are snapshotted when the pipeline is built; changing them afterwards does not
/// affect that pipeline. A pipeline built without options, or with all three left empty, emits
/// exactly as before: the two standard tags and nothing else, at no extra cost.
/// </para>
/// <para>
/// Enrichers, listeners and the severity provider run synchronously on the executing thread,
/// at the moment the event happens. An exception thrown by one propagates to the caller, like
/// an exception from an event handler. Enrichers run only while a listener is subscribed to the
/// event's instrument; listeners run whether or not anyone is collecting metrics.
/// </para>
/// </remarks>
public sealed class ResilionTelemetryOptions
{
    /// <summary>
    /// Gets the enrichers that add tags to every metric this pipeline emits, after the standard
    /// <see cref="ResilionTelemetry.PipelineNameTag"/> and <see cref="ResilionTelemetry.OperationKeyTag"/>.
    /// </summary>
    public IList<MeteringEnricher> MeteringEnrichers { get; } = new List<MeteringEnricher>();

    /// <summary>
    /// Gets the listeners invoked for every telemetry event this pipeline emits, after severity
    /// is resolved. Events with severity <see cref="ResilienceEventSeverity.None"/> are not delivered.
    /// </summary>
    public IList<Action<ResilienceTelemetryEvent>> TelemetryListeners { get; } = new List<Action<ResilienceTelemetryEvent>>();

    /// <summary>
    /// Gets or sets a function that overrides an event's default severity. Returning
    /// <see cref="ResilienceEventSeverity.None"/> suppresses the event entirely: no metric is
    /// recorded and no listener runs.
    /// </summary>
    public Func<ResilienceTelemetryEvent, ResilienceEventSeverity>? SeverityProvider { get; set; }
}

/// <summary>
/// Adds tags to a metric before it is recorded. Call
/// <see cref="TelemetryEnrichmentContext.AddTag(string, object?)"/> for each tag.
/// </summary>
/// <param name="context">The event being recorded and the tag list to add to.</param>
public delegate void MeteringEnricher(TelemetryEnrichmentContext context);

/// <summary>
/// The severity of a resilience telemetry event. Core Resilion has no logger: severity matters
/// only to <see cref="ResilionTelemetryOptions.TelemetryListeners"/>, such as a logging bridge,
/// and as a way to suppress an event with <see cref="None"/>.
/// </summary>
public enum ResilienceEventSeverity
{
    /// <summary>The event is suppressed: no metric, no listener.</summary>
    None = 0,

    /// <summary>Debug.</summary>
    Debug,

    /// <summary>Information. Default for circuit closed and chaos injections.</summary>
    Information,

    /// <summary>Warning. Default for retries, fallbacks, hedges and circuit half-open.</summary>
    Warning,

    /// <summary>Error. Default for circuit opened, timeouts and rate-limiter rejections.</summary>
    Error,

    /// <summary>Critical.</summary>
    Critical,
}
