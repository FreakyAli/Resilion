using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Xunit;

namespace Resilion.Tests;

/// <summary>
/// Per-pipeline telemetry options (future-plans #45): enrichers, listeners and severity.
/// Every pipeline gets a unique name and every assertion filters on it, because
/// <see cref="MeterListener"/> is process-global and test classes run in parallel.
/// </summary>
public class TelemetryEnrichmentTests
{
    private const string RetryInstrument = "resilion.retry.attempts";

    /// <summary>Records the tags of every measurement on one instrument for one pipeline.</summary>
    private sealed class TagRecorder : IDisposable
    {
        private readonly MeterListener _listener;

        public TagRecorder(string instrumentName, string pipelineName)
        {
            _listener = new MeterListener
            {
                InstrumentPublished = (instrument, l) =>
                {
                    if (instrument.Meter.Name == ResilionTelemetry.MeterName && instrument.Name == instrumentName)
                    {
                        l.EnableMeasurementEvents(instrument);
                    }
                },
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                var copy = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
                if (copy.TryGetValue(ResilionTelemetry.PipelineNameTag, out var name) && (string?)name == pipelineName)
                {
                    Measurements.Enqueue(copy);
                }
            });
            _listener.Start();
        }

        public ConcurrentQueue<Dictionary<string, object?>> Measurements { get; } = new();

        public void Dispose() => _listener.Dispose();
    }

    private static string UniqueName() => "enrich-" + Guid.NewGuid().ToString("N");

    private static RetryStrategyOptions OneRetry() => new() { MaxRetryAttempts = 1, Delay = RetryDelay.None };

    private static async Task FailOnceAsync(Pipeline pipeline)
    {
        var calls = 0;
        await pipeline.ExecuteAsync(_ => ++calls == 1
            ? throw new InvalidOperationException("fail")
            : new ValueTask<int>(calls));
    }

    [Fact]
    public async Task Enricher_AddsTagsAfterTheStandardOnes()
    {
        var name = UniqueName();
        using var recorder = new TagRecorder(RetryInstrument, name);
        var telemetry = new ResilionTelemetryOptions();
        telemetry.MeteringEnrichers.Add(c => c.AddTag("tenant", "contoso"));
        telemetry.MeteringEnrichers.Add(c => c.AddTag("severity", c.Event.Severity.ToString()));

        var pipeline = Pipeline.Create(b =>
        {
            b.Name = name;
            b.TelemetryOptions = telemetry;
            b.AddRetry(OneRetry());
        });
        await FailOnceAsync(pipeline);

        var tags = Assert.Single(recorder.Measurements);
        Assert.Equal(name, tags[ResilionTelemetry.PipelineNameTag]);
        Assert.True(tags.ContainsKey(ResilionTelemetry.OperationKeyTag));
        Assert.Equal("contoso", tags["tenant"]);
        Assert.Equal("Warning", tags["severity"]);
    }

    [Fact]
    public void Enricher_AppliesOnTheSynchronousPath()
    {
        var name = UniqueName();
        using var recorder = new TagRecorder(RetryInstrument, name);
        var telemetry = new ResilionTelemetryOptions();
        telemetry.MeteringEnrichers.Add(c => c.AddTag("path", "sync"));

        var pipeline = Pipeline.Create(b =>
        {
            b.Name = name;
            b.TelemetryOptions = telemetry;
            b.AddRetry(OneRetry());
        });
        var calls = 0;
        pipeline.Execute(_ => ++calls == 1 ? throw new InvalidOperationException("fail") : calls);

        Assert.Equal("sync", Assert.Single(recorder.Measurements)["path"]);
    }

    [Fact]
    public async Task WithoutOptions_OnlyTheStandardTagsAreEmitted()
    {
        var name = UniqueName();
        using var recorder = new TagRecorder(RetryInstrument, name);

        var pipeline = Pipeline.Create(b =>
        {
            b.Name = name;
            b.AddRetry(OneRetry());
        });
        await FailOnceAsync(pipeline);

        var tags = Assert.Single(recorder.Measurements);
        Assert.Equal(
            [ResilionTelemetry.OperationKeyTag, ResilionTelemetry.PipelineNameTag],
            tags.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Listener_ReceivesEventWithDefaultSeverity()
    {
        var name = UniqueName();
        var events = new List<ResilienceTelemetryEvent>();
        var telemetry = new ResilionTelemetryOptions();
        telemetry.TelemetryListeners.Add(events.Add);

        var pipeline = Pipeline.Create(b =>
        {
            b.Name = name;
            b.TelemetryOptions = telemetry;
            b.AddRetry(OneRetry());
        });
        await FailOnceAsync(pipeline);

        var e = Assert.Single(events);
        Assert.Equal(RetryInstrument, e.EventName);
        Assert.Equal(ResilienceEventSeverity.Warning, e.Severity);
        Assert.Equal(name, e.PipelineName);
    }

    [Fact]
    public async Task SeverityProvider_OverridesSeveritySeenByListenersAndEnrichers()
    {
        var name = UniqueName();
        using var recorder = new TagRecorder(RetryInstrument, name);
        var seen = new List<ResilienceEventSeverity>();
        var telemetry = new ResilionTelemetryOptions
        {
            SeverityProvider = _ => ResilienceEventSeverity.Critical,
        };
        telemetry.TelemetryListeners.Add(e => seen.Add(e.Severity));
        telemetry.MeteringEnrichers.Add(c => c.AddTag("severity", c.Event.Severity.ToString()));

        var pipeline = Pipeline.Create(b =>
        {
            b.Name = name;
            b.TelemetryOptions = telemetry;
            b.AddRetry(OneRetry());
        });
        await FailOnceAsync(pipeline);

        Assert.Equal([ResilienceEventSeverity.Critical], seen);
        Assert.Equal("Critical", Assert.Single(recorder.Measurements)["severity"]);
    }

    [Fact]
    public async Task SeverityNone_SuppressesMetricAndListeners()
    {
        var name = UniqueName();
        using var recorder = new TagRecorder(RetryInstrument, name);
        var listenerCalls = 0;
        var enricherCalls = 0;
        var telemetry = new ResilionTelemetryOptions
        {
            SeverityProvider = e => e.EventName == RetryInstrument ? ResilienceEventSeverity.None : e.Severity,
        };
        telemetry.TelemetryListeners.Add(_ => listenerCalls++);
        telemetry.MeteringEnrichers.Add(_ => enricherCalls++);

        var pipeline = Pipeline.Create(b =>
        {
            b.Name = name;
            b.TelemetryOptions = telemetry;
            b.AddRetry(OneRetry());
        });
        await FailOnceAsync(pipeline);

        Assert.Empty(recorder.Measurements);
        Assert.Equal(0, listenerCalls);
        Assert.Equal(0, enricherCalls);
    }

    [Fact]
    public async Task CircuitBreaker_OpenIsError()
    {
        var events = new List<ResilienceTelemetryEvent>();
        var telemetry = new ResilionTelemetryOptions();
        telemetry.TelemetryListeners.Add(events.Add);

        var pipeline = Pipeline.Create(b =>
        {
            b.TelemetryOptions = telemetry;
            b.AddCircuitBreaker(new CircuitBreakerStrategyOptions
            {
                FailureRatioThreshold = 0.5,
                MinimumThroughput = 2,
                BreakDuration = TimeSpan.FromMinutes(1),
            });
        });

        for (var i = 0; i < 2; i++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => pipeline.ExecuteAsync<int>(_ => throw new InvalidOperationException("fail")).AsTask());
        }

        var e = Assert.Single(events);
        Assert.Equal("resilion.circuit_breaker.state_changes", e.EventName);
        Assert.Equal(ResilienceEventSeverity.Error, e.Severity);
    }

    [Fact]
    public async Task Hedging_PerAttemptContextsCarryTheOptions()
    {
        var events = new ConcurrentQueue<string>();
        var telemetry = new ResilionTelemetryOptions();
        telemetry.TelemetryListeners.Add(e => events.Enqueue(e.EventName));

        var pipeline = Pipeline.Create<string>(b =>
        {
            b.TelemetryOptions = telemetry;
            b.AddHedging(new HedgingStrategyOptions<string>
                {
                    MaxHedgedAttempts = 2,
                    HedgingDelay = TimeSpan.Zero,
                    ShouldHandle = o => o.TryGetResult(out var r) && r == "fail",
                })
                .AddRetry(new RetryStrategyOptions<string>
                {
                    MaxRetryAttempts = 1,
                    Delay = RetryDelay.None,
                    ShouldHandle = o => o.TryGetResult(out var r) && r == "fail",
                });
        });

        await pipeline.ExecuteAsync(_ => new ValueTask<string>("fail"));

        // The retries run on hedging's per-attempt contexts; they are only seen if the
        // options were copied onto them.
        Assert.Equal(2, events.Count(n => n == RetryInstrument));
        Assert.Contains("resilion.hedging.attempts", events);
    }

    [Fact]
    public async Task Options_AreSnapshottedAtBuild()
    {
        var calls = 0;
        var telemetry = new ResilionTelemetryOptions();
        var pipeline = Pipeline.Create(b =>
        {
            b.TelemetryOptions = telemetry;
            b.AddRetry(OneRetry());
        });

        telemetry.TelemetryListeners.Add(_ => calls++);
        await FailOnceAsync(pipeline);

        Assert.Equal(0, calls);
    }

    [Fact]
    public void NullEnricher_ThrowsAtBuild()
    {
        var telemetry = new ResilionTelemetryOptions();
        telemetry.MeteringEnrichers.Add(null!);

        Assert.Throws<ArgumentException>(() => Pipeline.Create(b =>
        {
            b.TelemetryOptions = telemetry;
            b.AddRetry(OneRetry());
        }));
    }

    // ─── Nesting and composition ───────────────────────────────────────────────────────────

    private static (ResilionTelemetryOptions Options, ConcurrentQueue<ResilienceTelemetryEvent> Events) Listening()
    {
        var events = new ConcurrentQueue<ResilienceTelemetryEvent>();
        var options = new ResilionTelemetryOptions();
        options.TelemetryListeners.Add(events.Enqueue);
        return (options, events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NestedPipelineOnTheSameContext_DoesNotTakeOverTheOuterPipelinesTelemetry(bool innerSuspends)
    {
        var (outerOptions, outerEvents) = Listening();
        var outerName = UniqueName();
        var outer = Pipeline.Create(b =>
        {
            b.Name = outerName;
            b.TelemetryOptions = outerOptions;
            b.AddRetry(OneRetry());
        });
        var inner = Pipeline.Create(b => b.Name = UniqueName());

        var calls = 0;
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            var outcome = await outer.ExecuteOutcomeAsync<int, object?>(
                async (_, ctx) =>
                {
                    await inner.ExecuteOutcomeAsync<int, object?>(
                        async (_, _) =>
                        {
                            if (innerSuspends)
                            {
                                await Task.Yield();
                            }

                            return Outcome<int>.FromResult(0);
                        },
                        null,
                        ctx);

                    return ++calls == 1
                        ? Outcome<int>.FromException(new InvalidOperationException("fail"))
                        : Outcome<int>.FromResult(calls);
                },
                null,
                context);

            Assert.True(outcome.IsSuccess);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }

        var retry = Assert.Single(outerEvents);
        Assert.Equal(outerName, retry.PipelineName);
    }

    [Fact]
    public void NestedSyncPipelineOnTheSameContext_DoesNotTakeOverTheOuterPipelinesTelemetry()
    {
        var (outerOptions, outerEvents) = Listening();
        var outerName = UniqueName();
        var outer = Pipeline.Create(b =>
        {
            b.Name = outerName;
            b.TelemetryOptions = outerOptions;
            b.AddRetry(OneRetry());
        });
        var inner = Pipeline.Create(b => b.Name = UniqueName());

        var calls = 0;
        var context = ResilienceContextPool.Shared.Rent();
        try
        {
            outer.ExecuteOutcome<int, object?>(
                (_, ctx) =>
                {
                    inner.ExecuteOutcome<int, object?>((_, _) => Outcome<int>.FromResult(0), null, ctx);
                    return ++calls == 1
                        ? Outcome<int>.FromException(new InvalidOperationException("fail"))
                        : Outcome<int>.FromResult(calls);
                },
                null,
                context);
        }
        finally
        {
            ResilienceContextPool.Shared.Return(context);
        }

        var retry = Assert.Single(outerEvents);
        Assert.Equal(outerName, retry.PipelineName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ComposedPipeline_KeepsItsOwnTelemetryOptions(bool async)
    {
        var (innerOptions, innerEvents) = Listening();
        var composed = Pipeline.Create(b =>
        {
            b.TelemetryOptions = innerOptions;
            b.AddRetry(OneRetry());
        });
        var outer = Pipeline.Create(b => b.AddPipeline(composed));

        var calls = 0;
        if (async)
        {
            await outer.ExecuteAsync(_ => ++calls == 1
                ? throw new InvalidOperationException("fail")
                : new ValueTask<int>(calls));
        }
        else
        {
            outer.Execute(_ => ++calls == 1 ? throw new InvalidOperationException("fail") : calls);
        }

        Assert.Single(innerEvents);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StrategiesAfterAComposedPipeline_ReportWithTheOuterOptions(bool async)
    {
        var (innerOptions, innerEvents) = Listening();
        var (outerOptions, outerEvents) = Listening();
        var composed = Pipeline.Create(b =>
        {
            b.TelemetryOptions = innerOptions;
            b.AddTimeout(TimeSpan.FromMinutes(1));
        });
        var outer = Pipeline.Create(b =>
        {
            b.TelemetryOptions = outerOptions;
            b.AddPipeline(composed);
            b.AddRetry(OneRetry());
        });

        var calls = 0;
        if (async)
        {
            await outer.ExecuteAsync(_ => ++calls == 1
                ? throw new InvalidOperationException("fail")
                : new ValueTask<int>(calls));
        }
        else
        {
            outer.Execute(_ => ++calls == 1 ? throw new InvalidOperationException("fail") : calls);
        }

        Assert.Single(outerEvents);
        Assert.Empty(innerEvents);
    }
}
