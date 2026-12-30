using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;

namespace Resilion;

/// <summary>
/// The single place built-in strategies record a telemetry event. Without per-pipeline telemetry
/// options it is exactly the two-tag <c>Counter.Add</c> every emit site used to call.
/// </summary>
internal static class TelemetryEmitter
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Emit(Counter<long> instrument, ResilienceEventSeverity severity, ResilienceContext context)
    {
        if (context.Telemetry is { } telemetry)
        {
            telemetry.Emit(instrument, severity, context, default);
            return;
        }

        instrument.Add(
            1,
            new(ResilionTelemetry.PipelineNameTag, context.PipelineName),
            new(ResilionTelemetry.OperationKeyTag, context.OperationKey));
    }

    /// <summary>As <see cref="Emit(Counter{long}, ResilienceEventSeverity, ResilienceContext)"/>, with one extra tag.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Emit(
        Counter<long> instrument,
        ResilienceEventSeverity severity,
        ResilienceContext context,
        KeyValuePair<string, object?> extraTag)
    {
        if (context.Telemetry is { } telemetry)
        {
            telemetry.Emit(instrument, severity, context, extraTag);
            return;
        }

        instrument.Add(
            1,
            new(ResilionTelemetry.PipelineNameTag, context.PipelineName),
            new(ResilionTelemetry.OperationKeyTag, context.OperationKey),
            extraTag);
    }
}

/// <summary>
/// An immutable snapshot of <see cref="ResilionTelemetryOptions"/>, taken when the pipeline is
/// built and carried on <see cref="ResilienceContext.Telemetry"/> to the emit sites.
/// </summary>
internal sealed class PipelineTelemetry
{
    private readonly MeteringEnricher[] _enrichers;
    private readonly Action<ResilienceTelemetryEvent>[] _listeners;
    private readonly Func<ResilienceTelemetryEvent, ResilienceEventSeverity>? _severityProvider;

    private PipelineTelemetry(ResilionTelemetryOptions options)
    {
        _enrichers = [.. options.MeteringEnrichers];
        _listeners = [.. options.TelemetryListeners];
        _severityProvider = options.SeverityProvider;

        if (Array.IndexOf(_enrichers, null) >= 0 || Array.IndexOf(_listeners, null) >= 0)
        {
            throw new ArgumentException(
                "TelemetryOptions contains a null enricher or listener.", nameof(options));
        }
    }

    /// <summary>
    /// Returns <see langword="null"/> — the zero-cost path — when there is nothing to apply.
    /// </summary>
    public static PipelineTelemetry? Create(ResilionTelemetryOptions? options)
        => options is null
            || (options.MeteringEnrichers.Count == 0
                && options.TelemetryListeners.Count == 0
                && options.SeverityProvider is null)
            ? null
            : new PipelineTelemetry(options);

    public void Emit(
        Counter<long> instrument,
        ResilienceEventSeverity severity,
        ResilienceContext context,
        KeyValuePair<string, object?> extraTag)
    {
        var telemetryEvent = new ResilienceTelemetryEvent(instrument.Name, severity, context);
        if (_severityProvider is not null)
        {
            telemetryEvent = new ResilienceTelemetryEvent(instrument.Name, _severityProvider(telemetryEvent), context);
        }

        if (telemetryEvent.Severity == ResilienceEventSeverity.None)
        {
            return;
        }

        if (instrument.Enabled)
        {
            var tags = new TagList
            {
                { ResilionTelemetry.PipelineNameTag, context.PipelineName },
                { ResilionTelemetry.OperationKeyTag, context.OperationKey },
            };

            if (extraTag.Key is not null)
            {
                tags.Add(extraTag);
            }

            foreach (var enricher in _enrichers)
            {
                enricher(new TelemetryEnrichmentContext(ref tags, telemetryEvent));
            }

            instrument.Add(1, in tags);
        }

        foreach (var listener in _listeners)
        {
            listener(telemetryEvent);
        }
    }
}
