using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Resilion.Http.Tests;

/// <summary>
/// Features that were built separately and meet here: synchronous <c>Send</c> (#66), the
/// <c>Retry-After</c> delay (#63), sync delays on the <see cref="TimeProvider"/> (#9), and the
/// composable standard pipeline (#69).
/// </summary>
public class CrossFeatureTests
{
    private static readonly Uri Endpoint = new("https://example.test/data");

    private static StubHttpMessageHandler RetryAfterOneHourThenOk()
        => new((_, attempt, _) =>
        {
            if (attempt > 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }

            var throttled = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            throttled.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return Task.FromResult(throttled);
        });

    [Fact]
    public void SyncSend_RetryAfterWait_IsDrivenByTheContainersFakeClock()
    {
        // A one-hour Retry-After on the synchronous path: it can only complete quickly if the
        // sync wait is measured by the DI-registered FakeTimeProvider. The total and attempt
        // timeouts run on the same fake clock, so they are raised out of the way.
        var time = new FakeTimeProvider();
        var stub = RetryAfterOneHourThenOk();
        var (provider, client) = TestClientFactory.Build(
            stub,
            b => b.AddStandardResilienceHandler(o =>
            {
                o.TotalRequestTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromDays(1) };
                o.AttemptTimeout = new TimeoutStrategyOptions { Timeout = TimeSpan.FromDays(1) };
            }),
            services => services.AddSingleton<TimeProvider>(time));
        using var _ = provider;

        HttpResponseMessage? response = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { response = client.Send(new HttpRequestMessage(HttpMethod.Get, Endpoint)); }
            catch (Exception ex) { error = ex; }
        })
        { IsBackground = true };
        thread.Start();

        Assert.False(thread.Join(TimeSpan.FromMilliseconds(300)), "Retried before the fake hour passed.");

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!thread.Join(TimeSpan.FromMilliseconds(10)) && DateTime.UtcNow < deadline)
        {
            time.Advance(TimeSpan.FromMinutes(30));
        }

        Assert.False(thread.IsAlive, "Send did not complete after the fake clock passed Retry-After.");
        Assert.Null(error);
        Assert.Equal(HttpStatusCode.OK, response!.StatusCode);
        Assert.Equal(2, stub.SyncSends);
    }

    [Fact]
    public void SyncSend_ThroughTheComposableStandardPipeline_Retries()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddResilienceHandler("composed", p => p.AddStandardResilienceStrategies(o =>
                o.Retry = o.Retry with { Delay = RetryDelay.None })));
        using var _ = provider;

        using var response = client.Send(new HttpRequestMessage(HttpMethod.Get, Endpoint));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.SyncSends);
    }
}
