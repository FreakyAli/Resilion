using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Resilion.Http.Configuration;
using Xunit;

namespace Resilion.Http.Tests;

/// <summary>
/// <c>IConfiguration</c> binding for the standard handlers' options — future-plans #75.
/// </summary>
public class ConfigurationBindingTests
{
    private static readonly Uri Endpoint = new("https://example.test/data");

    private static IConfigurationSection Section(params (string Key, string Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v =>
                new KeyValuePair<string, string?>("Http:" + v.Key, v.Value)))
            .Build()
            .GetSection("Http");

    private static T Bind<T>(IConfigurationSection section)
        where T : new()
    {
        var configuration = new T();
        section.Bind(configuration);
        return configuration;
    }

    // ─── Defaults ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ResilienceConfiguration_Defaults_MatchTheOptionsDefaults()
    {
        var defaults = new HttpStandardResilienceOptions();
        var applied = new HttpStandardResilienceOptions();

        new HttpStandardResilienceConfiguration().ApplyTo(applied);

        Assert.Equal(defaults.TotalRequestTimeout, applied.TotalRequestTimeout);
        Assert.Equal(defaults.Retry, applied.Retry);
        Assert.Equal(defaults.CircuitBreaker, applied.CircuitBreaker);
        Assert.Equal(defaults.AttemptTimeout, applied.AttemptTimeout);
        Assert.Equal(defaults.RequestReplay, applied.RequestReplay);
    }

    [Fact]
    public void HedgingConfiguration_Defaults_MatchTheOptionsDefaults()
    {
        var defaults = new HttpStandardHedgingOptions();
        var applied = new HttpStandardHedgingOptions();

        new HttpStandardHedgingConfiguration().ApplyTo(applied);

        Assert.Equal(defaults.TotalRequestTimeout, applied.TotalRequestTimeout);
        Assert.Equal(defaults.Hedging, applied.Hedging);
        Assert.Equal(defaults.CircuitBreaker, applied.CircuitBreaker);
        Assert.Equal(defaults.AttemptTimeout, applied.AttemptTimeout);
    }

    [Fact]
    public void PartialSection_KeepsTheHttpDefaultsForEveryOtherKey()
    {
        var defaults = new HttpStandardResilienceOptions();
        var applied = new HttpStandardResilienceOptions();

        Bind<HttpStandardResilienceConfiguration>(Section(
                ("Retry:MaxRetryAttempts", "5"),
                ("CircuitBreaker:BreakDuration", "00:01:00")))
            .ApplyTo(applied);

        Assert.Equal(defaults.Retry with { MaxRetryAttempts = 5 }, applied.Retry);
        Assert.Equal(defaults.CircuitBreaker with { BreakDuration = TimeSpan.FromMinutes(1) }, applied.CircuitBreaker);
        Assert.Equal(defaults.TotalRequestTimeout, applied.TotalRequestTimeout);
        Assert.Equal(defaults.AttemptTimeout, applied.AttemptTimeout);
    }

    [Fact]
    public void EverySection_BindsOntoTheOptions()
    {
        var applied = new HttpStandardResilienceOptions();

        Bind<HttpStandardResilienceConfiguration>(Section(
                ("TotalRequestTimeout:Timeout", "00:01:00"),
                ("Retry:MaxRetryAttempts", "2"),
                ("Retry:UseJitter", "false"),
                ("Retry:MaxDelay", "00:00:20"),
                ("Retry:Delay:Kind", "Linear"),
                ("Retry:Delay:BaseDelay", "00:00:03"),
                ("CircuitBreaker:FailureRatioThreshold", "0.25"),
                ("CircuitBreaker:MinimumThroughput", "20"),
                ("CircuitBreaker:SamplingDuration", "00:00:15"),
                ("CircuitBreaker:BreakDuration", "00:00:07"),
                ("AttemptTimeout:Timeout", "00:00:04"),
                ("RequestReplay", "CloneRequest")))
            .ApplyTo(applied);

        Assert.Equal(TimeSpan.FromMinutes(1), applied.TotalRequestTimeout.Timeout);
        Assert.Equal(2, applied.Retry.MaxRetryAttempts);
        Assert.False(applied.Retry.UseJitter);
        Assert.Equal(TimeSpan.FromSeconds(20), applied.Retry.MaxDelay);
        Assert.Equal(RetryDelay.Linear(TimeSpan.FromSeconds(3)), applied.Retry.Delay);
        Assert.Equal(0.25, applied.CircuitBreaker.FailureRatioThreshold);
        Assert.Equal(20, applied.CircuitBreaker.MinimumThroughput);
        Assert.Equal(TimeSpan.FromSeconds(15), applied.CircuitBreaker.SamplingDuration);
        Assert.Equal(TimeSpan.FromSeconds(7), applied.CircuitBreaker.BreakDuration);
        Assert.Equal(TimeSpan.FromSeconds(4), applied.AttemptTimeout.Timeout);
        Assert.Equal(HttpRequestReplay.CloneRequest, applied.RequestReplay);
    }

    [Fact]
    public void ApplyTo_KeepsDelegatesAlreadyOnTheOptions()
    {
        Func<Outcome<HttpResponseMessage>, bool> shouldHandle = _ => true;
        ResilienceEventHandler<RetryAttemptEvent<HttpResponseMessage>> onRetry = _ => default;
        var options = new HttpStandardResilienceOptions();
        options.Retry = options.Retry with { ShouldHandle = shouldHandle, OnRetry = onRetry };

        Bind<HttpStandardResilienceConfiguration>(Section(("Retry:MaxRetryAttempts", "7"))).ApplyTo(options);

        Assert.Equal(7, options.Retry.MaxRetryAttempts);
        Assert.Same(shouldHandle, options.Retry.ShouldHandle);
        Assert.Same(onRetry, options.Retry.OnRetry);
    }

    [Fact]
    public void NullSection_LeavesThatLegUntouched()
    {
        var options = new HttpStandardResilienceOptions();
        options.Retry = options.Retry with { MaxRetryAttempts = 9 };

        new HttpStandardResilienceConfiguration { Retry = null }.ApplyTo(options);

        Assert.Equal(9, options.Retry.MaxRetryAttempts);
    }

    [Fact]
    public void HedgingSection_BindsOntoTheOptions()
    {
        var applied = new HttpStandardHedgingOptions();

        Bind<HttpStandardHedgingConfiguration>(Section(
                ("Hedging:MaxHedgedAttempts", "4"),
                ("Hedging:HedgingDelay", "-00:00:00.0010000")))
            .ApplyTo(applied);

        Assert.Equal(4, applied.Hedging.MaxHedgedAttempts);
        Assert.Equal(System.Threading.Timeout.InfiniteTimeSpan, applied.Hedging.HedgingDelay);
    }

    // ─── Through the handler ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task StandardHandler_FromSection_RetriesTransientStatusAsConfigured()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError);
        var section = Section(
            ("Retry:MaxRetryAttempts", "1"),
            ("Retry:Delay:Kind", "Constant"),
            ("Retry:Delay:BaseDelay", "00:00:00"));

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardResilienceHandler(section));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        // A 500 is retried, so the null ShouldHandle still became IsTransient.
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(2, stub.Sends);
    }

    [Fact]
    public async Task StandardHandler_FromSection_StillHonoursRetryAfter()
    {
        var delays = new List<TimeSpan>();
        var stub = new StubHttpMessageHandler((_, attempt, _) =>
        {
            var response = new HttpResponseMessage(attempt == 0 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK);
            if (attempt == 0)
            {
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            }

            return Task.FromResult(response);
        });
        var section = Section(
            ("Retry:Delay:Kind", "Constant"),
            ("Retry:Delay:BaseDelay", "00:10:00"));

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardResilienceHandler(
            section,
            o => o.Retry = o.Retry with { OnRetry = e => { delays.Add(e.RetryDelay); return default; } }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([TimeSpan.Zero], delays);
    }

    [Fact]
    public async Task StandardHandler_ConfigureRunsAfterTheSection()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError);
        var section = Section(
            ("Retry:MaxRetryAttempts", "5"),
            ("Retry:Delay:Kind", "Constant"),
            ("Retry:Delay:BaseDelay", "00:00:00"));

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardResilienceHandler(
            section,
            o => o.Retry = o.Retry with { MaxRetryAttempts = 1 }));
        using var _ = provider;

        await client.GetAsync(Endpoint);

        Assert.Equal(2, stub.Sends);
    }

    [Fact]
    public async Task StandardHandler_RequestReplayFromSection_ClonesEachAttempt()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        var section = Section(
            ("RequestReplay", "CloneRequest"),
            ("Retry:Delay:Kind", "Constant"),
            ("Retry:Delay:BaseDelay", "00:00:00"));

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardResilienceHandler(section));
        using var _ = provider;

        await client.GetAsync(Endpoint);

        Assert.Equal(2, stub.Requests.Count);
        Assert.NotSame(stub.Requests[0], stub.Requests[1]);
    }

    [Fact]
    public async Task StandardHandler_MissingSection_UsesTheDefaults()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var section = Section().GetSection("DoesNotExist");

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardResilienceHandler(section));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, stub.Sends);
    }

    [Fact]
    public async Task HedgingHandler_FromSection_RunsTheConfiguredAttempts()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError);
        var section = Section(
            ("Hedging:MaxHedgedAttempts", "3"),
            ("Hedging:HedgingDelay", "-00:00:00.0010000"));

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardHedgingHandler(section));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(3, stub.Sends);
    }

    [Fact]
    public void NullSection_Throws()
    {
        var services = new ServiceCollection();
        var builder = services.AddHttpClient("api");

        Assert.Throws<ArgumentNullException>(() => builder.AddStandardResilienceHandler((IConfigurationSection)null!));
        Assert.Throws<ArgumentNullException>(() => builder.AddStandardHedgingHandler((IConfigurationSection)null!));
    }

    [Fact]
    public void ThroughputOnly_KeepsTheHttpBreakerDefaults_OnBothHandlers()
    {
        var section = Section(("CircuitBreaker:MinimumThroughput", "20"));

        var standard = new HttpStandardResilienceOptions();
        Bind<HttpStandardResilienceConfiguration>(section).ApplyTo(standard);
        Assert.Equal(new HttpStandardResilienceOptions().CircuitBreaker with { MinimumThroughput = 20 }, standard.CircuitBreaker);

        var hedging = new HttpStandardHedgingOptions();
        Bind<HttpStandardHedgingConfiguration>(section).ApplyTo(hedging);
        Assert.Equal(new HttpStandardHedgingOptions().CircuitBreaker with { MinimumThroughput = 20 }, hedging.CircuitBreaker);
    }
}
