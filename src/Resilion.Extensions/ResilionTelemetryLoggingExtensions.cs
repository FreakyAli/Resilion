using Microsoft.Extensions.Logging;

namespace Resilion.Extensions;

/// <summary>
/// Bridges Resilion telemetry events to <see cref="ILogger"/>.
/// </summary>
public static class ResilionTelemetryLoggingExtensions
{
    private static readonly EventId ResilienceEventId = new(1, "ResilienceEvent");

    /// <summary>
    /// Adds a listener that logs every telemetry event the pipeline emits, at the log level
    /// matching its <see cref="ResilienceTelemetryEvent.Severity"/>.
    /// </summary>
    /// <param name="options">The telemetry options to add the listener to.</param>
    /// <param name="logger">The logger to write to.</param>
    /// <returns>The same options, for chaining.</returns>
    /// <remarks>
    /// Severity <see cref="ResilienceEventSeverity.None"/> suppresses an event before any listener
    /// runs, so a suppressed event is never logged. Use
    /// <see cref="ResilionTelemetryOptions.SeverityProvider"/> to change a level or silence an event.
    /// </remarks>
    public static ResilionTelemetryOptions AddLogging(this ResilionTelemetryOptions options, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        options.TelemetryListeners.Add(telemetryEvent =>
        {
            var level = ToLogLevel(telemetryEvent.Severity);
            if (!logger.IsEnabled(level))
            {
                return;
            }

            logger.Log(
                level,
                ResilienceEventId,
                "Resilience event {EventName} in pipeline {PipelineName}, operation {OperationKey}",
                telemetryEvent.EventName,
                telemetryEvent.PipelineName,
                telemetryEvent.OperationKey);
        });

        return options;
    }

    private static LogLevel ToLogLevel(ResilienceEventSeverity severity) => severity switch
    {
        ResilienceEventSeverity.Debug => LogLevel.Debug,
        ResilienceEventSeverity.Information => LogLevel.Information,
        ResilienceEventSeverity.Warning => LogLevel.Warning,
        ResilienceEventSeverity.Error => LogLevel.Error,
        ResilienceEventSeverity.Critical => LogLevel.Critical,
        _ => LogLevel.None,
    };
}
