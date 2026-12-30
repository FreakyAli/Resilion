using Microsoft.Extensions.Logging;
using Xunit;

namespace Resilion.Extensions.Tests;

public class TelemetryLoggingTests
{
    private sealed class RecordingLogger(LogLevel minimum) : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= minimum;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    private static Pipeline RetryPipeline(ResilionTelemetryOptions telemetry) => Pipeline.Create(b =>
    {
        b.Name = "logged";
        b.TelemetryOptions = telemetry;
        b.AddRetry(new RetryStrategyOptions { MaxRetryAttempts = 1, Delay = RetryDelay.None });
    });

    private static void FailOnce(Pipeline pipeline)
    {
        var calls = 0;
        pipeline.Execute(_ => ++calls == 1 ? throw new InvalidOperationException("fail") : calls);
    }

    [Fact]
    public void AddLogging_LogsEventAtSeverityLevel()
    {
        var logger = new RecordingLogger(LogLevel.Trace);
        FailOnce(RetryPipeline(new ResilionTelemetryOptions().AddLogging(logger)));

        var (level, message) = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("resilion.retry.attempts", message);
        Assert.Contains("logged", message);
    }

    [Fact]
    public void AddLogging_SkipsDisabledLevels()
    {
        var logger = new RecordingLogger(LogLevel.Error);
        FailOnce(RetryPipeline(new ResilionTelemetryOptions().AddLogging(logger)));

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public void AddLogging_SuppressedEventIsNotLogged()
    {
        var logger = new RecordingLogger(LogLevel.Trace);
        var telemetry = new ResilionTelemetryOptions { SeverityProvider = _ => ResilienceEventSeverity.None }
            .AddLogging(logger);
        FailOnce(RetryPipeline(telemetry));

        Assert.Empty(logger.Entries);
    }
}
