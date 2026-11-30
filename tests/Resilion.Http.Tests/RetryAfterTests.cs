using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Resilion.Http.Tests;

/// <summary>
/// <c>Retry-After</c> honouring — future-plans #63.
/// </summary>
public class RetryAfterTests
{
    private static readonly Uri Endpoint = new("https://example.test/data");

    // A fallback delay that would blow the standard handler's 30s total timeout if it were used,
    // so a test that passes quickly proves the header won.
    private static readonly RetryDelay TenMinutes = RetryDelay.Constant(TimeSpan.FromMinutes(10));

    private static HttpResponseMessage WithRetryAfter(HttpStatusCode status, RetryConditionHeaderValue value)
    {
        var response = new HttpResponseMessage(status);
        response.Headers.RetryAfter = value;
        return response;
    }

    private static StubHttpMessageHandler RetryAfterZeroThenOk(HttpStatusCode status = HttpStatusCode.TooManyRequests)
        => new((_, attempt, _) => Task.FromResult(attempt == 0
            ? WithRetryAfter(status, new RetryConditionHeaderValue(TimeSpan.Zero))
            : new HttpResponseMessage(HttpStatusCode.OK)));

    // ── Header parsing ───────────────────────────────────────────

    [Fact]
    public void DeltaSeconds_IsReturnedAsIs()
    {
        using var response = WithRetryAfter(
            HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(TimeSpan.FromSeconds(120)));

        Assert.Equal(TimeSpan.FromSeconds(120), HttpRetryAfter.GetDelay(response));
    }

    [Fact]
    public void HttpDate_IsMeasuredAgainstTheResponsesOwnDateHeader()
    {
        // Measuring against the server's Date cancels client/server clock skew, and makes this
        // deterministic: the local clock is never consulted.
        var serverNow = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var response = WithRetryAfter(
            HttpStatusCode.ServiceUnavailable, new RetryConditionHeaderValue(serverNow.AddSeconds(90)));
        response.Headers.Date = serverNow;

        Assert.Equal(TimeSpan.FromSeconds(90), HttpRetryAfter.GetDelay(response));
    }

    [Fact]
    public void HttpDateInThePast_IsZero()
    {
        var serverNow = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        using var response = WithRetryAfter(
            HttpStatusCode.ServiceUnavailable, new RetryConditionHeaderValue(serverNow.AddSeconds(-30)));
        response.Headers.Date = serverNow;

        Assert.Equal(TimeSpan.Zero, HttpRetryAfter.GetDelay(response));
    }

    [Fact]
    public void NoHeader_OrNoResponse_IsNull()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);

        Assert.Null(HttpRetryAfter.GetDelay(response));
        Assert.Null(HttpRetryAfter.GetDelay((HttpResponseMessage?)null));
    }

    [Fact]
    public void ExceptionOutcome_IsNull()
    {
        var args = new RetryDelayGeneratorArgs<HttpResponseMessage>(
            1,
            Outcome<HttpResponseMessage>.FromException(new HttpRequestException("down")),
            ResilienceContextPool.Shared.Rent());

        Assert.Null(HttpRetryAfter.GetDelay(args));
    }

    // ── Standard handler wiring ──────────────────────────────────

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task StandardHandler_HonoursRetryAfterByDefault(HttpStatusCode status)
    {
        var delays = new List<TimeSpan>();
        var stub = RetryAfterZeroThenOk(status);

        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardResilienceHandler(o => o.Retry = o.Retry with
            {
                Delay = TenMinutes,
                OnRetry = e => { delays.Add(e.RetryDelay); return default; },
            }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.Sends);
        Assert.Equal([TimeSpan.Zero], delays);
    }

    [Fact]
    public async Task StandardHandler_ReplacingRetryWholesale_StillHonoursRetryAfter()
    {
        // The default is applied at build time, not in the options initializer, so `new()` keeps it.
        var delays = new List<TimeSpan>();
        var stub = RetryAfterZeroThenOk();

        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardResilienceHandler(o => o.Retry = new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = 1,
                Delay = TenMinutes,
                OnRetry = e => { delays.Add(e.RetryDelay); return default; },
            }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([TimeSpan.Zero], delays);
    }

    [Fact]
    public async Task StandardHandler_OptOut_IgnoresTheHeader()
    {
        var delays = new List<TimeSpan>();
        var stub = new StubHttpMessageHandler((_, attempt, _) => Task.FromResult(attempt == 0
            ? WithRetryAfter(HttpStatusCode.TooManyRequests, new RetryConditionHeaderValue(TimeSpan.FromHours(1)))
            : new HttpResponseMessage(HttpStatusCode.OK)));

        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardResilienceHandler(o => o.Retry = o.Retry with
            {
                Delay = RetryDelay.None,
                DelayGenerator = _ => null,
                OnRetry = e => { delays.Add(e.RetryDelay); return default; },
            }));
        using var _ = provider;

        var response = await client.GetAsync(Endpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([TimeSpan.Zero], delays);
    }
}
