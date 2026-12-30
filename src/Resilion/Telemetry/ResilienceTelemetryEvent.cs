using System.Diagnostics;

namespace Resilion;

/// <summary>
/// A telemetry event emitted by a built-in strategy: a retry, a circuit state change, a timeout,
/// a fallback, a hedge, a rate-limiter rejection or a chaos injection.
/// </summary>
/// <remarks>
/// The event can be stored, except for <see cref="Context"/>: contexts are pooled, so read it
/// only inside the callback that receives the event.
/// </remarks>
public readonly struct ResilienceTelemetryEvent
{
    internal ResilienceTelemetryEvent(string eventName, ResilienceEventSeverity severity, ResilienceContext context)
    {
        EventName = eventName;
        Severity = severity;
        Context = context;
        PipelineName = context.PipelineName;
        OperationKey = context.OperationKey;
    }

    /// <summary>
    /// Gets the name of the instrument the event is recorded on, for example
    /// <c>resilion.retry.attempts</c>.
    /// </summary>
    public string EventName { get; }

    /// <summary>Gets the event's severity, after any <see cref="ResilionTelemetryOptions.SeverityProvider"/>.</summary>
    public ResilienceEventSeverity Severity { get; }

    /// <summary>
    /// Gets the context of the execution that raised the event. Valid only inside the callback
    /// that receives the event; afterwards it may belong to another execution.
    /// </summary>
    public ResilienceContext Context { get; }

    /// <summary>Gets the name of the pipeline that raised the event, if it has one.</summary>
    public string? PipelineName { get; }

    /// <summary>Gets the operation key of the execution, if one was set.</summary>
    public string? OperationKey { get; }
}

/// <summary>
/// Passed to a <see cref="MeteringEnricher"/>: the event being recorded and the tag list to add to.
/// </summary>
/// <remarks>
/// Tags are added to a stack-allocated tag list, so up to eight tags in total — two of them
/// the standard pipeline and operation tags — record without allocating.
/// </remarks>
public readonly ref struct TelemetryEnrichmentContext
{
    private readonly ref TagList _tags;

    internal TelemetryEnrichmentContext(ref TagList tags, ResilienceTelemetryEvent telemetryEvent)
    {
        _tags = ref tags;
        Event = telemetryEvent;
    }

    /// <summary>Gets the event being recorded.</summary>
    public ResilienceTelemetryEvent Event { get; }

    /// <summary>Adds a tag to the metric being recorded.</summary>
    /// <param name="key">The tag name.</param>
    /// <param name="value">The tag value.</param>
    public void AddTag(string key, object? value) => _tags.Add(key, value);
}
