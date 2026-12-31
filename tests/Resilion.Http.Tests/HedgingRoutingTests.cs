using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Resilion.Http.Tests;

/// <summary>
/// <see cref="HttpStandardHedgingOptions.RouteAttempt"/> — future-plans #74.
/// </summary>
public class HedgingRoutingTests
{
    private static readonly Uri Endpoint = new("https://primary.test/data?id=7");

    private static readonly Uri[] Hosts =
    [
        new("https://primary.test/"),
        new("https://replica-a.test/"),
        new("https://replica-b.test/"),
    ];

    private static Uri? ByAttempt(HttpRoutingArgs args)
        => new(Hosts[args.AttemptNumber], args.Request.RequestUri!.PathAndQuery);

    /// <summary>Answers every request with <paramref name="status"/> and records its URI.</summary>
    private static StubHttpMessageHandler Recording(ConcurrentQueue<Uri> uris, HttpStatusCode status)
        => new((request, _, _) =>
        {
            uris.Enqueue(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status));
        });

    private static Action<HttpStandardHedgingOptions> Sequential(int attempts, Func<HttpRoutingArgs, Uri?> router)
        => o =>
        {
            o.Hedging = o.Hedging with
            {
                MaxHedgedAttempts = attempts,
                HedgingDelay = System.Threading.Timeout.InfiniteTimeSpan,
            };
            o.RouteAttempt = router;
        };

    [Fact]
    public async Task Async_SequentialHedging_SendsEachAttemptToItsRoute()
    {
        var uris = new ConcurrentQueue<Uri>();
        var stub = Recording(uris, HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardHedgingHandler(Sequential(3, ByAttempt)));
        using var _ = provider;

        using var response = await client.GetAsync(Endpoint);

        Assert.Equal(
            ["https://primary.test/data?id=7", "https://replica-a.test/data?id=7", "https://replica-b.test/data?id=7"],
            uris.Select(u => u.ToString()));
    }

    [Fact]
    public async Task Async_ParallelHedging_SendsEachAttemptToADistinctRoute()
    {
        var uris = new ConcurrentQueue<Uri>();
        var stub = Recording(uris, HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardHedgingHandler(o =>
        {
            o.Hedging = o.Hedging with { MaxHedgedAttempts = 3, HedgingDelay = TimeSpan.Zero };
            o.RouteAttempt = ByAttempt;
        }));
        using var _ = provider;

        using var response = await client.GetAsync(Endpoint);

        Assert.Equal(
            ["primary.test", "replica-a.test", "replica-b.test"],
            uris.Select(u => u.Host).Order());
    }

    [Fact]
    public void Sync_SequentialHedging_SendsEachAttemptToItsRoute()
    {
        var uris = new ConcurrentQueue<Uri>();
        var stub = Recording(uris, HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardHedgingHandler(Sequential(3, ByAttempt)));
        using var _ = provider;

        using var response = client.Send(new HttpRequestMessage(HttpMethod.Get, Endpoint));

        Assert.Equal(3, stub.SyncSends);
        Assert.Equal(["primary.test", "replica-a.test", "replica-b.test"], uris.Select(u => u.Host));
    }

    [Fact]
    public async Task NullRoute_KeepsTheOriginalUri()
    {
        var uris = new ConcurrentQueue<Uri>();
        var stub = Recording(uris, HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(Sequential(2, args => args.AttemptNumber == 0 ? null : ByAttempt(args))));
        using var _ = provider;

        using var response = await client.GetAsync(Endpoint);

        Assert.Equal(["primary.test", "replica-a.test"], uris.Select(u => u.Host));
    }

    [Fact]
    public async Task RelativeRoute_ResolvesAgainstTheOriginalUri()
    {
        var uris = new ConcurrentQueue<Uri>();
        var stub = Recording(uris, HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(Sequential(2, args => args.AttemptNumber == 0 ? null : new Uri("/fallback", UriKind.Relative))));
        using var _ = provider;

        using var response = await client.GetAsync(Endpoint);

        Assert.Equal(["https://primary.test/data?id=7", "https://primary.test/fallback"], uris.Select(u => u.ToString()));
    }

    [Fact]
    public async Task CallersRequest_IsNotRetargeted()
    {
        var stub = Recording(new ConcurrentQueue<Uri>(), HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardHedgingHandler(Sequential(3, ByAttempt)));
        using var _ = provider;

        using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint);
        using var response = await client.SendAsync(request);

        Assert.Equal(Endpoint, request.RequestUri);
        Assert.Same(request, response.RequestMessage);
    }

    [Fact]
    public async Task ThrowingRouter_FailsTheAttemptWithoutSending()
    {
        var stub = Recording(new ConcurrentQueue<Uri>(), HttpStatusCode.OK);

        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(Sequential(2, _ => throw new InvalidOperationException("no route"))));
        using var _ = provider;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetAsync(Endpoint));

        Assert.Equal("no route", ex.Message);
        Assert.Equal(0, stub.Sends);
    }

    [Fact]
    public async Task ComposedIntoAddResilienceHandler_StillRoutes()
    {
        var uris = new ConcurrentQueue<Uri>();
        var stub = Recording(uris, HttpStatusCode.InternalServerError);

        var (provider, client) = TestClientFactory.Build(stub, b => b.AddResilienceHandler(
            "routed",
            pb => pb.AddStandardHedgingStrategies(Sequential(2, ByAttempt)),
            HttpRequestReplay.CloneRequest));
        using var _ = provider;

        using var response = await client.GetAsync(Endpoint);

        Assert.Equal(["primary.test", "replica-a.test"], uris.Select(u => u.Host));
    }

    [Fact]
    public void Routing_KeepsSequentialHedgingNonConcurrent()
    {
        // The routing strategy declares that it never overlaps attempts, so a sequential routed
        // pipeline still gets eager disposal of discarded responses.
        var pipeline = new PipelineBuilder<HttpResponseMessage>()
            .AddStandardHedgingStrategies(Sequential(2, ByAttempt))
            .Build();

        Assert.False(pipeline.MayRunAttemptsConcurrently);
    }
}
