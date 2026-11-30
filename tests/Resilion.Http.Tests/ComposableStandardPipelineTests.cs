using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Resilion.Chaos;
using Xunit;

namespace Resilion.Http.Tests;

/// <summary>
/// <c>AddStandardResilienceStrategies</c> / <c>AddStandardHedgingStrategies</c> — future-plans #69.
/// </summary>
/// <remarks>
/// The behavioural tests are theories over both paths, so every claim about the standard
/// pipeline's shape is checked against the standard handler and the composable path alike. The
/// ordering is pinned behaviourally rather than by inspecting the builder: retry wraps the
/// circuit breaker, the attempt timeout is inside retry, the total timeout is outside it, and
/// anything composed after the standard strategies is inside the attempt timeout.
/// </remarks>
public class ComposableStandardPipelineTests
{
    private static readonly Uri Endpoint = new("https://example.test/data");

    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(10);

    // A fallback delay that would blow the 30s total timeout if it were used, so a test that
    // passes quickly proves the Retry-After header won.
    private static readonly RetryDelay TenMinutes = RetryDelay.Constant(TimeSpan.FromMinutes(10));

    public enum PipelinePath
    {
        StandardHandler,
        Composed,
    }

    private static void Register(
        IHttpClientBuilder builder,
        PipelinePath path,
        Action<HttpStandardResilienceOptions> configure)
    {
        if (path == PipelinePath.StandardHandler)
        {
            builder.AddStandardResilienceHandler(configure);
        }
        else
        {
            builder.AddResilienceHandler("composed", b => b.AddStandardResilienceStrategies(configure));
        }
    }

    private static StubHttpMessageHandler RetryAfterZeroThenOk()
        => new((_, attempt, _) =>
        {
            if (attempt > 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }

            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return Task.FromResult(response);
        });

    private static StubHttpMessageHandler HangsOnFakeTime(FakeTimeProvider fakeTime, SemaphoreSlim entered)
        => new(async (_, _, ct) =>
        {
            entered.Release();
            await Task.Delay(TimeSpan.FromMinutes(1), fakeTime, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

    // ─── Same strategies, same order, same HTTP defaults — on both paths ────────────────────

    [Theory]
    [InlineData(PipelinePath.StandardHandler)]
    [InlineData(PipelinePath.Composed)]
    public async Task Async_TransientStatus_IsRetriedUntilSuccess(PipelinePath path)
    {
        var stub = StubHttpMessageHandler.WithStatuses(
            HttpStatusCode.InternalServerError, HttpStatusCode.BadGateway, HttpStatusCode.OK);

        var (provider, client) = TestClientFactory.Build(stub, b =>
            Register(b, path, o => o.Retry = o.Retry with { Delay = RetryDelay.None }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, stub.Sends);
    }

    [Theory]
    [InlineData(PipelinePath.StandardHandler)]
    [InlineData(PipelinePath.Composed)]
    public async Task Async_ConfigureDelegate_IsApplied(PipelinePath path)
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b =>
            Register(b, path, o => o.Retry = o.Retry with { MaxRetryAttempts = 5, Delay = RetryDelay.None }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(6, stub.Sends); // 1 initial + 5 retries, not the default 3
    }

    [Theory]
    [InlineData(PipelinePath.StandardHandler)]
    [InlineData(PipelinePath.Composed)]
    public async Task Async_RetryAfter_IsHonoured(PipelinePath path)
    {
        var stub = RetryAfterZeroThenOk();

        var (provider, client) = TestClientFactory.Build(stub, b =>
            Register(b, path, o => o.Retry = o.Retry with { Delay = TenMinutes }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint).WaitAsync(Guard);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.Sends);
    }

    [Theory]
    [InlineData(PipelinePath.StandardHandler)]
    [InlineData(PipelinePath.Composed)]
    public async Task Async_NullShouldHandleAndDelayGenerator_GetTheHttpDefaults(PipelinePath path)
    {
        // A wholesale replacement leaves both ShouldHandle and DelayGenerator null. The 503 is only
        // retried if the transient predicate was substituted, and only quickly if the Retry-After
        // reader was.
        var stub = RetryAfterZeroThenOk();

        var (provider, client) = TestClientFactory.Build(stub, b =>
            Register(b, path, o => o.Retry = new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = 1,
                Delay = TenMinutes,
            }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint).WaitAsync(Guard);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.Sends);
    }

    [Theory]
    [InlineData(PipelinePath.StandardHandler)]
    [InlineData(PipelinePath.Composed)]
    public async Task Async_CircuitBreaker_IsInsideRetry(PipelinePath path)
    {
        // Inside retry, every attempt is a sample: ONE call with one retry produces the two
        // failures the breaker needs. Outside retry, one call would be one sample and the breaker
        // would still be closed.
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b =>
            Register(b, path, o =>
            {
                o.Retry = o.Retry with { MaxRetryAttempts = 1, Delay = RetryDelay.None };
                o.CircuitBreaker = o.CircuitBreaker with
                {
                    FailureRatioThreshold = 0.5,
                    MinimumThroughput = 2,
                    BreakDuration = TimeSpan.FromSeconds(30),
                };
            }));
        using var _ = provider;

        (await client.GetAsync(Endpoint)).Dispose();
        Assert.Equal(2, stub.Sends);

        await Assert.ThrowsAnyAsync<CircuitBrokenException>(() => client.GetAsync(Endpoint));
        Assert.Equal(2, stub.Sends);
    }

    [Theory]
    [InlineData(PipelinePath.StandardHandler)]
    [InlineData(PipelinePath.Composed)]
    public async Task Async_AttemptTimeout_IsInsideRetry_AndUsesTheContainersTimeProvider(PipelinePath path)
    {
        var fakeTime = new FakeTimeProvider();
        var entered = new SemaphoreSlim(0);
        var stub = HangsOnFakeTime(fakeTime, entered);

        var (provider, client) = TestClientFactory.Build(
            stub,
            b => Register(b, path, o =>
            {
                o.AttemptTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(1) };
                o.Retry = o.Retry with { MaxRetryAttempts = 1, Delay = RetryDelay.None };
            }),
            s => s.AddSingleton<TimeProvider>(fakeTime));
        using var _ = provider;

        var request = client.GetAsync(Endpoint);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.True(await entered.WaitAsync(Guard));
            fakeTime.Advance(TimeSpan.FromSeconds(2));
        }

        var ex = await Assert.ThrowsAsync<TimeoutRejectedException>(() => request.WaitAsync(Guard));

        Assert.Equal(TimeSpan.FromSeconds(1), ex.ConfiguredTimeout);
        Assert.Equal(2, stub.Sends);
    }

    [Theory]
    [InlineData(PipelinePath.StandardHandler)]
    [InlineData(PipelinePath.Composed)]
    public async Task Async_TotalTimeout_IsOutsideRetry(PipelinePath path)
    {
        var fakeTime = new FakeTimeProvider();
        var entered = new SemaphoreSlim(0);
        var stub = HangsOnFakeTime(fakeTime, entered);

        var (provider, client) = TestClientFactory.Build(
            stub,
            b => Register(b, path, o =>
            {
                o.TotalRequestTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(3) };
                o.AttemptTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(2) };
                o.Retry = o.Retry with { MaxRetryAttempts = 5, Delay = RetryDelay.None };
            }),
            s => s.AddSingleton<TimeProvider>(fakeTime));
        using var _ = provider;

        var request = client.GetAsync(Endpoint);

        Assert.True(await entered.WaitAsync(Guard));
        fakeTime.Advance(TimeSpan.FromSeconds(2)); // attempt timeout fires; retried

        Assert.True(await entered.WaitAsync(Guard));
        fakeTime.Advance(TimeSpan.FromSeconds(1)); // total timeout fires, ending the retries

        var ex = await Assert.ThrowsAsync<TimeoutRejectedException>(() => request.WaitAsync(Guard));

        Assert.Equal(TimeSpan.FromSeconds(3), ex.ConfiguredTimeout);
        Assert.Equal(2, stub.Sends); // 5 retries allowed; the total timeout stopped them
    }

    // ─── Validation is identical ────────────────────────────────────────────────────────────

    public static TheoryData<string> InvalidConfigurations => new() { "attempt-longer-than-total", "null-retry" };

    private static void ApplyInvalid(string configuration, HttpStandardResilienceOptions o)
    {
        switch (configuration)
        {
            case "attempt-longer-than-total":
                o.TotalRequestTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(1) };
                o.AttemptTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(30) };
                break;
            case "null-retry":
                o.Retry = null!;
                break;
        }
    }

    [Theory]
    [MemberData(nameof(InvalidConfigurations))]
    public void InvalidOptions_FailIdenticallyOnBothPaths_WhenTheClientIsCreated(string configuration)
    {
        Exception Capture(PipelinePath path) => Assert.ThrowsAny<Exception>(() =>
            TestClientFactory.Build(
                StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK),
                b => Register(b, path, o => ApplyInvalid(configuration, o))));

        var standard = Capture(PipelinePath.StandardHandler);
        var composed = Capture(PipelinePath.Composed);

        Assert.Equal(standard.GetType(), composed.GetType());
        Assert.Equal(standard.Message, composed.Message);
    }

    [Fact]
    public void InvalidHedgingOptions_FailIdenticallyOnBothPaths()
    {
        static void Invalid(HttpStandardHedgingOptions o)
        {
            o.TotalRequestTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(1) };
            o.AttemptTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(30) };
        }

        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);

        var standard = Assert.Throws<InvalidOperationException>(() =>
            TestClientFactory.Build(stub, b => b.AddStandardHedgingHandler(Invalid)));
        var composed = Assert.Throws<InvalidOperationException>(() =>
            TestClientFactory.Build(stub, b => b.AddResilienceHandler(
                "composed", p => p.AddStandardHedgingStrategies(Invalid), HttpRequestReplay.CloneRequest)));

        Assert.Equal(standard.Message, composed.Message);
    }

    // ─── Composing additions: chaos goes innermost ──────────────────────────────────────────

    [Fact]
    public async Task Async_InjectedChaosOutcome_IsRetriedByTheStandardRetry()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var warnings = new List<string>();
        var injections = 0;

        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddResilienceHandler("chaos", p =>
            {
                p.OnValidationWarning = warnings.Add;
                p.AddStandardResilienceStrategies(o => o.Retry = o.Retry with { Delay = RetryDelay.None })
                    .AddChaosOutcome(new ChaosOutcomeStrategyOptions<HttpResponseMessage>
                    {
                        InjectionRate = 1.0,
                        Randomizer = () => 0.0,
                        EnabledGenerator = _ => Volatile.Read(ref injections) < 2,
                        OutcomeGenerator = _ => Outcome<HttpResponseMessage>.FromResult(
                            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
                        OnOutcomeInjected = _ =>
                        {
                            Interlocked.Increment(ref injections);
                            return default;
                        },
                    });
            }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        // Two injected 503s, both retried by the standard retry; the third attempt reached the
        // network. And chaos-last passes ordering validation without a warning.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, injections);
        Assert.Equal(1, stub.Sends);
        Assert.Empty(warnings);
    }

    [Fact]
    public async Task Async_ChaosBeforeTheStandardStrategies_IsNotRetried_AndWarns()
    {
        // The misordering docs/chaos.md warns about, reproduced to prove the ordering validator
        // sees the standard strategies as real strategies it can reason about.
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var warnings = new List<string>();

        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddResilienceHandler("chaos", p =>
            {
                p.OnValidationWarning = warnings.Add;
                p.AddChaosOutcome(new ChaosOutcomeStrategyOptions<HttpResponseMessage>
                    {
                        InjectionRate = 1.0,
                        Randomizer = () => 0.0,
                        OutcomeGenerator = _ => Outcome<HttpResponseMessage>.FromResult(
                            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
                    })
                    .AddStandardResilienceStrategies(o => o.Retry = o.Retry with { Delay = RetryDelay.None });
            }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(0, stub.Sends);
        Assert.Contains(warnings, w => w.Contains("not innermost", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Async_StrategiesComposedAfter_RunInsideTheAttemptTimeout()
    {
        var fakeTime = new FakeTimeProvider();
        var entered = new SemaphoreSlim(0);
        var invocations = 0;
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);

        var (provider, client) = TestClientFactory.Build(
            stub,
            b => b.AddResilienceHandler("composed", p => p
                .AddStandardResilienceStrategies(o =>
                {
                    o.AttemptTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromSeconds(1) };
                    o.Retry = o.Retry with { MaxRetryAttempts = 1, Delay = RetryDelay.None };
                })
                .AddStrategy("hang-once", async (context, next) =>
                {
                    if (Interlocked.Increment(ref invocations) == 1)
                    {
                        entered.Release();
                        try
                        {
                            await Task.Delay(TimeSpan.FromMinutes(1), fakeTime, context.CancellationToken);
                        }
                        catch (OperationCanceledException ex)
                        {
                            return Outcome<HttpResponseMessage>.FromException(ex);
                        }
                    }

                    return await next(context);
                })),
            s => s.AddSingleton<TimeProvider>(fakeTime));
        using var _ = provider;

        var request = client.GetAsync(Endpoint);
        Assert.True(await entered.WaitAsync(Guard));
        fakeTime.Advance(TimeSpan.FromSeconds(2));

        // The hung addition was cut off by the attempt timeout and the attempt retried — so the
        // addition sits inside both.
        var response = await request.WaitAsync(Guard);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, invocations);
        Assert.Equal(1, stub.Sends);
    }

    // ─── What lives outside the pipeline: request replay and the time provider ─────────────

    [Theory]
    [InlineData(HttpRequestReplay.ReuseRequest)]
    [InlineData(HttpRequestReplay.CloneRequest)]
    public void RequestReplay_IsSeededFromTheHandler(HttpRequestReplay handlerMode)
    {
        HttpRequestReplay? seen = null;

        var (provider, _) = TestClientFactory.Build(
            StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK),
            b => b.AddResilienceHandler(
                "composed", p => p.AddStandardResilienceStrategies(o => seen = o.RequestReplay), handlerMode));
        using var _p = provider;

        Assert.Equal(handlerMode, seen);
    }

    [Fact]
    public void RequestReplay_ChangedOnTheComposablePath_ThrowsRatherThanBeingIgnored()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => TestClientFactory.Build(
            StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK),
            b => b.AddResilienceHandler(
                "composed", p => p.AddStandardResilienceStrategies(o => o.RequestReplay = HttpRequestReplay.CloneRequest))));

        Assert.Contains("requestReplay argument", ex.Message);
        Assert.Contains("CloneRequest", ex.Message);
    }

    [Fact]
    public async Task Async_RequestReplay_SetToTheHandlersMode_IsAccepted()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError, HttpStatusCode.OK);

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddResilienceHandler(
            "composed",
            p => p.AddStandardResilienceStrategies(o =>
            {
                o.RequestReplay = HttpRequestReplay.CloneRequest;
                o.Retry = o.Retry with { Delay = RetryDelay.None };
            }),
            HttpRequestReplay.CloneRequest));
        using var _ = provider;

        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = new StringContent("body") };
        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // The handler really cloned: neither attempt sent the caller's instance.
        Assert.All(stub.Requests, sent => Assert.NotSame(request, sent));
    }

    [Fact]
    public void OutsideAnHttpHandler_RequestReplayIsIgnored_AndTheBuilderClockIsUntouched()
    {
        var builderClock = new FakeTimeProvider();
        var optionsClock = new FakeTimeProvider();
        TimeProvider? seeded = null;

        var builder = new PipelineBuilder<HttpResponseMessage> { TimeProvider = builderClock };
        builder.AddStandardResilienceStrategies(o =>
        {
            seeded = o.TimeProvider;
            o.TimeProvider = optionsClock;
            o.RequestReplay = HttpRequestReplay.CloneRequest; // no handler, nothing to replay
        });

        Assert.Same(builderClock, seeded);
        Assert.Same(builderClock, builder.TimeProvider);
        Assert.NotNull(builder.Build());
    }

    [Fact]
    public async Task Async_OptionsTimeProvider_DrivesTheStandardStrategies()
    {
        var fakeTime = new FakeTimeProvider();
        var entered = new SemaphoreSlim(0);

        using var pipeline = new PipelineBuilder<HttpResponseMessage>()
            .AddStandardResilienceStrategies(o =>
            {
                o.TimeProvider = fakeTime;
                o.Retry = o.Retry with { MaxRetryAttempts = 0 };
            })
            .Build();

        var execution = pipeline.ExecuteAsync(async ct =>
        {
            entered.Release();
            await Task.Delay(TimeSpan.FromMinutes(1), fakeTime, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }).AsTask();

        Assert.True(await entered.WaitAsync(Guard));
        fakeTime.Advance(TimeSpan.FromSeconds(11)); // past the 10s default attempt timeout

        var ex = await Assert.ThrowsAsync<TimeoutRejectedException>(() => execution.WaitAsync(Guard));
        Assert.Equal(TimeSpan.FromSeconds(10), ex.ConfiguredTimeout);
    }

    // ─── Hedging ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Hedging_InAReuseRequestHandler_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => TestClientFactory.Build(
            StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK),
            b => b.AddResilienceHandler("composed", p => p.AddStandardHedgingStrategies())));

        Assert.Contains("CloneRequest", ex.Message);
    }

    [Fact]
    public async Task Async_Hedging_InACloneRequestHandler_KeepsTheTransientDefault()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError, HttpStatusCode.OK);

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddResilienceHandler(
            "composed",
            p => p.AddStandardHedgingStrategies(o => o.Hedging = new HedgingStrategyOptions<HttpResponseMessage>
            {
                MaxHedgedAttempts = 2,
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
            }),
            HttpRequestReplay.CloneRequest));
        using var _ = provider;

        using var response = await client.GetAsync(Endpoint).WaitAsync(Guard);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.Sends);
    }

    // ─── Arguments ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void NullArguments_Throw()
    {
        var builder = new PipelineBuilder<HttpResponseMessage>();

        Assert.Equal("builder", Assert.Throws<ArgumentNullException>(
            () => HttpPipelineBuilderExtensions.AddStandardResilienceStrategies(null!)).ParamName);
        Assert.Equal("builder", Assert.Throws<ArgumentNullException>(
            () => HttpPipelineBuilderExtensions.AddStandardHedgingStrategies(null!)).ParamName);
        Assert.Equal("configure", Assert.Throws<ArgumentNullException>(
            () => builder.AddStandardResilienceStrategies(null!)).ParamName);
        Assert.Equal("configure", Assert.Throws<ArgumentNullException>(
            () => builder.AddStandardHedgingStrategies(null!)).ParamName);
    }
}
