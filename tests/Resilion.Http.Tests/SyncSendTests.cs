using System.Net;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Resilion.Http.Tests;

/// <summary>
/// Synchronous <c>HttpClient.Send</c> through the resilience handler.
/// </summary>
/// <remarks>
/// The sync path runs the pipeline with <c>ExecuteOutcome</c> and each attempt with the inner
/// handler's <c>Send</c>, so every assertion that matters on the async path — retries, loser
/// disposal, request replay — is repeated here against the sync one. <c>SyncSends</c> on the stub
/// proves the attempts really arrived synchronously rather than through <c>SendAsync</c>.
/// <para>
/// Reads use <see cref="HttpCompletionOption.ResponseHeadersRead"/>, as in
/// <see cref="ResponseDisposalTests"/>, so <see cref="HttpClient"/> does not buffer and dispose
/// the content itself.
/// </para>
/// </remarks>
public class SyncSendTests
{
    private static readonly Uri Endpoint = new("https://example.test/data");

    private static readonly TimeSpan DeadlockTimeout = TimeSpan.FromSeconds(10);

    private static HttpResponseMessage Send(HttpClient client, HttpRequestMessage request)
        => client.Send(request, HttpCompletionOption.ResponseHeadersRead);

    private static HttpResponseMessage Send(HttpClient client)
        => Send(client, new HttpRequestMessage(HttpMethod.Get, Endpoint));

    private static HttpRequestMessage PostWith(HttpContent content)
        => new(HttpMethod.Post, Endpoint) { Content = content };

    private static Action<IHttpClientBuilder> Standard(HttpRequestReplay replay = HttpRequestReplay.ReuseRequest)
        => b => b.AddStandardResilienceHandler(o =>
        {
            o.RequestReplay = replay;
            o.Retry = o.Retry with { Delay = RetryDelay.None };
        });

    private static (StubHttpMessageHandler Stub, List<DisposeTrackingContent> Contents) TrackingStub(
        params HttpStatusCode[] statuses)
    {
        var contents = new List<DisposeTrackingContent>();
        var stub = new StubHttpMessageHandler((_, attempt, _) =>
        {
            var content = new DisposeTrackingContent();
            lock (contents) { contents.Add(content); }
            return Task.FromResult(new HttpResponseMessage(
                statuses[Math.Min(attempt, statuses.Length - 1)]) { Content = content });
        });

        return (stub, contents);
    }

    private static string ReadBody(HttpRequestMessage request)
    {
        using var reader = new StreamReader(request.Content!.ReadAsStream());
        return reader.ReadToEnd();
    }

    // ─── Retry ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Send_RetriesATransientStatus_ThenSucceeds()
    {
        var stub = StubHttpMessageHandler.WithStatuses(
            HttpStatusCode.ServiceUnavailable, HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, Standard());
        using var scope = provider;

        using var response = Send(client);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, stub.Sends);
        Assert.Equal(3, stub.SyncSends);
    }

    [Fact]
    public void Send_RetriesATransportFailure_ThenSucceeds()
    {
        var stub = new StubHttpMessageHandler((_, attempt, _) => attempt == 0
            ? Task.FromException<HttpResponseMessage>(new HttpRequestException("connection reset"))
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var (provider, client) = TestClientFactory.Build(stub, Standard());
        using var scope = provider;

        using var response = Send(client);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.SyncSends);
    }

    [Fact]
    public void Send_RetriesExhausted_ReturnsTheLastResponse_NotThrows()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError);
        var (provider, client) = TestClientFactory.Build(stub, Standard());
        using var scope = provider;

        using var response = Send(client);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(4, stub.SyncSends);
    }

    [Fact]
    public void Send_AttemptTimeout_CancelsTheBlockedAttempt_AndSurfacesTimeoutRejected()
    {
        // The per-attempt timeout must reach the inner handler's token on the sync path too, or a
        // hung synchronous send would never be abandoned.
        var stub = new StubHttpMessageHandler(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardResilienceHandler(o =>
        {
            o.Retry = o.Retry with { MaxRetryAttempts = 1, Delay = RetryDelay.None };
            o.AttemptTimeout = new() { Timeout = TimeSpan.FromMilliseconds(100) };
        }));
        using var scope = provider;

        Assert.Throws<TimeoutRejectedException>(() => Send(client));
        Assert.Equal(2, stub.SyncSends);
    }

    [Fact]
    public void Send_CustomHandler_RunsThePipeline()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b => b.AddResilienceHandler("custom", p =>
            p.AddRetry(new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = 2,
                Delay = RetryDelay.None,
                ShouldHandle = HttpResiliencePredicates.IsTransient,
            })));
        using var scope = provider;

        using var response = Send(client);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.SyncSends);
    }

    // ─── Response disposal ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Send_DiscardedResponses_AreDisposed_AndTheWinnerIsNot()
    {
        var (stub, contents) = TrackingStub(
            HttpStatusCode.InternalServerError, HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, Standard());
        using var scope = provider;

        using var response = Send(client);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, contents.Count);
        Assert.True(contents[0].IsDisposed, "first 500 was leaked");
        Assert.True(contents[1].IsDisposed, "second 500 was leaked");
        Assert.False(contents[2].IsDisposed, "the returned response must not be disposed");
    }

    [Fact]
    public void Send_PreviousResponse_IsDisposedBeforeTheNextAttemptStarts()
    {
        var contents = new List<DisposeTrackingContent>();
        var observations = new List<bool>();

        var stub = new StubHttpMessageHandler((_, attempt, _) =>
        {
            if (attempt > 0)
            {
                lock (contents) { observations.Add(contents[attempt - 1].IsDisposed); }
            }

            var content = new DisposeTrackingContent();
            lock (contents) { contents.Add(content); }
            return Task.FromResult(new HttpResponseMessage(
                attempt < 2 ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
            { Content = content });
        });

        var (provider, client) = TestClientFactory.Build(stub, Standard());
        using var scope = provider;

        using var response = Send(client);

        Assert.Equal(2, observations.Count);
        Assert.All(observations, disposed =>
            Assert.True(disposed, "the previous attempt's response was still open"));
    }

    [Fact]
    public void Send_RetriesExhausted_AllButTheReturnedResponse_AreDisposed()
    {
        var (stub, contents) = TrackingStub(HttpStatusCode.InternalServerError);
        var (provider, client) = TestClientFactory.Build(stub, Standard());
        using var scope = provider;

        using var response = Send(client);

        Assert.Equal(4, contents.Count);
        for (var i = 0; i < 3; i++)
        {
            Assert.True(contents[i].IsDisposed, $"attempt {i} was leaked");
        }

        Assert.False(contents[3].IsDisposed);
    }

    [Fact]
    public void Send_FinalFailureThrown_EveryResponseIsDisposed()
    {
        // 500, 500, then a transport failure on the last attempt: nothing is returned, so nothing
        // may be left open.
        var contents = new List<DisposeTrackingContent>();
        var stub = new StubHttpMessageHandler((_, attempt, _) =>
        {
            if (attempt == 3)
            {
                return Task.FromException<HttpResponseMessage>(new HttpRequestException("down"));
            }

            var content = new DisposeTrackingContent();
            lock (contents) { contents.Add(content); }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = content });
        });

        var (provider, client) = TestClientFactory.Build(stub, Standard());
        using var scope = provider;

        Assert.Throws<HttpRequestException>(() => Send(client));
        Assert.Equal(3, contents.Count);
        Assert.All(contents, c => Assert.True(c.IsDisposed));
    }

    // ─── Request replay ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void Send_ReuseRequest_SendsTheSameInstance_WithoutBuffering()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, Standard(HttpRequestReplay.ReuseRequest));
        using var scope = provider;

        var content = new TrackingHttpContent("body");
        using var original = PostWith(content);
        using var response = Send(client, original);

        Assert.Equal(2, stub.Requests.Count);
        Assert.All(stub.Requests, r => Assert.Same(original, r));
        Assert.Equal(0, content.Serializations);
    }

    [Fact]
    public void Send_CloneRequest_SendsADistinctClonePerAttempt_BufferingOnceSynchronously()
    {
        var bodies = new List<string>();
        var stub = new StubHttpMessageHandler((request, attempt, _) =>
        {
            lock (bodies) { bodies.Add(ReadBody(request)); }
            return Task.FromResult(new HttpResponseMessage(
                attempt < 2 ? HttpStatusCode.InternalServerError : HttpStatusCode.OK));
        });
        var (provider, client) = TestClientFactory.Build(stub, Standard(HttpRequestReplay.CloneRequest));
        using var scope = provider;

        var content = new TrackingHttpContent("payload");
        content.Headers.TryAddWithoutValidation("Content-Type", "text/plain");
        using var original = PostWith(content);
        original.Headers.TryAddWithoutValidation("X-Trace", "abc");

        using var response = Send(client, original);

        var sent = stub.Requests;
        Assert.Equal(3, sent.Count);
        Assert.All(sent, r => Assert.NotSame(original, r));
        Assert.Equal(3, sent.Distinct().Count());
        Assert.All(bodies, b => Assert.Equal("payload", b));
        Assert.All(sent, r => Assert.Equal("abc", Assert.Single(r.Headers.GetValues("X-Trace"))));
        Assert.All(sent, r => Assert.Equal("text/plain", r.Content!.Headers.ContentType!.MediaType));

        // Once up front, through the synchronous serializer — no sync-over-async read of the body.
        Assert.Equal(1, content.Serializations);
        Assert.Equal(1, content.SyncSerializations);

        // The clones are disposed; the caller gets a response pointing at their own request.
        Assert.Same(original, response.RequestMessage);
    }

    [Fact]
    public void Send_CloneRequest_CallbacksSeeTheLiveCallerRequest_NotADisposedClone()
    {
        var seen = new List<HttpRequestMessage?>();
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardResilienceHandler(o =>
        {
            o.RequestReplay = HttpRequestReplay.CloneRequest;
            o.Retry = o.Retry with
            {
                Delay = RetryDelay.None,
                OnRetry = e => { seen.Add(e.Context.GetRequestMessage()); return default; },
            };
        }));
        using var scope = provider;

        using var original = PostWith(new StringContent("body"));
        using var response = Send(client, original);

        Assert.Same(original, Assert.Single(seen));
    }

    [Fact]
    public void Send_CloneRequest_ContentWithoutASyncSerializer_ThrowsNotSupported_BeforeSending()
    {
        // The BCL's own sync send has the same requirement, so this is not a Resilion limitation:
        // the content would have failed HttpClient.Send without the handler too.
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, Standard(HttpRequestReplay.CloneRequest));
        using var scope = provider;

        using var request = PostWith(new AsyncOnlyHttpContent());

        Assert.Throws<NotSupportedException>(() => Send(client, request));
        Assert.Equal(0, stub.Sends);
    }

    // ─── SynchronizationContext ─────────────────────────────────────────────────────────────

    [Fact]
    public void Send_UnderASynchronizationContext_DoesNotDeadlock()
    {
        // Retries, clones, and an async OnRetry that genuinely suspends: the one piece of async
        // work on this path goes through Resilion's sync-over-async helper, which clears the
        // context. Everything else is synchronous, so nothing is ever posted to the dead end.
        var stub = StubHttpMessageHandler.WithStatuses(
            HttpStatusCode.InternalServerError, HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardResilienceHandler(o =>
        {
            o.RequestReplay = HttpRequestReplay.CloneRequest;
            o.Retry = o.Retry with
            {
                Delay = RetryDelay.None,
                OnRetry = async _ => await Task.Delay(10),
            };
        }));
        using var scope = provider;

        var deadEnd = new DeadEndSynchronizationContext();
        var (completed, status, error) = SyncContextTestSupport.RunOnContext(
            deadEnd,
            () =>
            {
                using var request = PostWith(new StringContent("body"));
                using var response = Send(client, request);
                return response.StatusCode;
            },
            DeadlockTimeout);

        Assert.True(completed, "HttpClient.Send deadlocked under a SynchronizationContext");
        Assert.Null(error);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(3, stub.SyncSends);
        Assert.Equal(0, deadEnd.Posts);
    }

    // ─── Hedging ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Send_StandardHedging_DefaultLatencyMode_ThrowsNotSupported_BeforeSending()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b => b.AddStandardHedgingHandler());
        using var scope = provider;

        using var request = PostWith(new TrackingHttpContent("body"));
        var ex = Assert.Throws<NotSupportedException>(() => Send(client, request));

        Assert.Contains("latency mode", ex.Message);
        Assert.Contains("SendAsync", ex.Message);
        Assert.Contains("InfiniteTimeSpan", ex.Message);
        Assert.Equal(0, stub.Sends);

        // Refused before the body was buffered, not after.
        Assert.Equal(0, ((TrackingHttpContent)request.Content!).Serializations);
    }

    [Fact]
    public void Send_StandardHedging_ParallelMode_ThrowsNotSupported()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(o => o.Hedging = o.Hedging with { HedgingDelay = TimeSpan.Zero }));
        using var scope = provider;

        var ex = Assert.Throws<NotSupportedException>(() => Send(client));

        Assert.Contains("parallel mode", ex.Message);
        Assert.Equal(0, stub.Sends);
    }

    [Fact]
    public void Send_StandardHedging_WithADelayGenerator_ThrowsNotSupported()
    {
        // Even a generator that would answer InfiniteTimeSpan: it cannot be evaluated up front, and
        // the core sync hedging path refuses every generator for the same reason.
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(o => o.Hedging = o.Hedging with
            {
                HedgingDelay = Timeout.InfiniteTimeSpan,
                HedgingDelayGenerator = _ => Timeout.InfiniteTimeSpan,
            }));
        using var scope = provider;

        var ex = Assert.Throws<NotSupportedException>(() => Send(client));

        Assert.Contains("HedgingDelayGenerator", ex.Message);
        Assert.Equal(0, stub.Sends);
    }

    [Fact]
    public void Send_StandardHedging_SingleAttemptWithTheDefaultDelay_ThrowsNotSupported_BeforeBuffering()
    {
        // One attempt never overlaps, but the core sync path still refuses a finite delay, so the
        // handler must refuse up front rather than buffer and then fail inside the pipeline.
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(o => o.Hedging = o.Hedging with { MaxHedgedAttempts = 1 }));
        using var scope = provider;

        using var request = PostWith(new TrackingHttpContent("body"));
        Assert.Throws<NotSupportedException>(() => Send(client, request));

        Assert.Equal(0, stub.Sends);
        Assert.Equal(0, ((TrackingHttpContent)request.Content!).Serializations);
    }

    [Fact]
    public void Send_StandardHedging_SingleAttemptWithADelayGenerator_ThrowsNotSupported_BeforeBuffering()
    {
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(o => o.Hedging = o.Hedging with
            {
                MaxHedgedAttempts = 1,
                HedgingDelay = Timeout.InfiniteTimeSpan,
                HedgingDelayGenerator = _ => Timeout.InfiniteTimeSpan,
            }));
        using var scope = provider;

        using var request = PostWith(new TrackingHttpContent("body"));
        var ex = Assert.Throws<NotSupportedException>(() => Send(client, request));

        Assert.Contains("HedgingDelayGenerator", ex.Message);
        Assert.Equal(0, stub.Sends);
        Assert.Equal(0, ((TrackingHttpContent)request.Content!).Serializations);
    }

    [Fact]
    public void Send_StandardHedging_SequentialMode_HedgesOneAttemptAfterAnother()
    {
        var (stub, contents) = TrackingStub(HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(o => o.Hedging = o.Hedging with
            {
                HedgingDelay = Timeout.InfiniteTimeSpan,
            }));
        using var scope = provider;

        using var original = PostWith(new StringContent("body"));
        using var response = Send(client, original);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, stub.SyncSends);

        // The hedging handler always clones; the losing 500 is disposed and the winner is not.
        Assert.All(stub.Requests, r => Assert.NotSame(original, r));
        Assert.True(contents[0].IsDisposed, "the losing response was leaked");
        Assert.False(contents[1].IsDisposed);
        Assert.Same(original, response.RequestMessage);
    }

    [Fact]
    public async Task Send_StandardHedging_RefusalCheck_DoesNotRerunConfigure()
    {
        // The refusal is read from the built pipeline, so neither async nor sync sends run the
        // caller's configure delegate again.
        var configureCalls = 0;
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(o =>
            {
                Interlocked.Increment(ref configureCalls);
                o.Hedging = o.Hedging with { HedgingDelay = Timeout.InfiniteTimeSpan };
            }));
        using var scope = provider;

        using (await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, Endpoint)))
        {
        }

        var afterAsync = Volatile.Read(ref configureCalls);

        using (Send(client))
        {
        }

        using (Send(client))
        {
        }

        Assert.Equal(afterAsync, Volatile.Read(ref configureCalls));
    }

    [Fact]
    public void Send_StandardHedging_RefusalFollowsTheBuiltPipeline_NotLaterOptions()
    {
        // Built sequential; any later evaluation of the options would see latency mode, as a
        // configuration section changed after the build would.
        var configureCalls = 0;
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b =>
            b.AddStandardHedgingHandler(o => o.Hedging = o.Hedging with
            {
                HedgingDelay = Interlocked.Increment(ref configureCalls) == 1
                    ? Timeout.InfiniteTimeSpan
                    : TimeSpan.FromSeconds(2),
            }));
        using var scope = provider;

        using var response = Send(client);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, stub.Sends);
    }

    [Fact]
    public void Send_CustomPipelineWithLatencyHedging_IsRefusedByTheCoreGuard_WithoutSending()
    {
        // A caller-built pipeline cannot be inspected up front, so the handler cannot pre-empt it.
        // Hedging's own sync guard still refuses rather than silently running sequentially, and
        // it does so before any attempt is sent.
        var stub = StubHttpMessageHandler.WithStatuses(HttpStatusCode.OK);
        var (provider, client) = TestClientFactory.Build(stub, b => b.AddResilienceHandler(
            "custom",
            p => p.AddHedging(new HedgingStrategyOptions<HttpResponseMessage>
            {
                HedgingDelay = TimeSpan.FromSeconds(2),
                ShouldHandle = HttpResiliencePredicates.IsTransient,
            }),
            HttpRequestReplay.CloneRequest));
        using var scope = provider;

        Assert.Throws<InvalidOperationException>(() => Send(client));
        Assert.Equal(0, stub.Sends);
    }
}
