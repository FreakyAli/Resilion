using System.Net.Http;

namespace Resilion.Http.Internal;

/// <summary>
/// Executes each outbound request through a <see cref="Pipeline{TResult}"/> of
/// <see cref="HttpResponseMessage"/>.
/// </summary>
/// <remarks>
/// <see cref="SendAsync"/> and <see cref="Send"/> are two separate execution paths through the
/// same pipeline — <see cref="Pipeline{TResult}.ExecuteOutcomeAsync{TState}"/> and
/// <see cref="Pipeline{TResult}.ExecuteOutcome{TState}"/> — and share everything else: request
/// replay, response disposal, and the request message published on the context. Neither is
/// implemented by blocking on the other.
/// </remarks>
internal sealed class ResilienceHandler : DelegatingHandler
{
    private readonly Pipeline<HttpResponseMessage> _pipeline;
    private readonly HttpRequestReplay _replay;
    private readonly bool _sequentialAttempts;
    private readonly Lazy<string?>? _syncSendRefusal;

    /// <param name="pipeline">The pipeline to execute each request through.</param>
    /// <param name="replay">Whether each attempt sends the original request or a clone.</param>
    /// <param name="sequentialAttempts">
    /// <see langword="true"/> when attempts cannot overlap, which lets a discarded response be
    /// disposed as soon as the next attempt begins rather than at the end of the pipeline.
    /// </param>
    /// <param name="syncSendRefusal">
    /// Resolves, on the first synchronous send, why this handler's pipeline cannot honour
    /// <c>HttpClient.Send</c>; <see langword="null"/> or a <see langword="null"/> value when it
    /// can. Lazy so that the — typically async-only — majority never pays to work it out.
    /// </param>
    internal ResilienceHandler(
        Pipeline<HttpResponseMessage> pipeline,
        HttpRequestReplay replay,
        bool sequentialAttempts,
        Lazy<string?>? syncSendRefusal = null)
    {
        _pipeline = pipeline;
        _replay = replay;
        _sequentialAttempts = sequentialAttempts;
        _syncSendRefusal = syncSendRefusal;
    }

    /// <summary>
    /// The state handed to the pipeline callback.
    /// </summary>
    /// <remarks>
    /// A struct passed as <c>TState</c> with a <c>static</c> lambda, so executing a request adds no
    /// closure allocation of its own on top of the pipeline's.
    /// </remarks>
    private readonly struct SendState
    {
        internal SendState(
            ResilienceHandler handler,
            HttpRequestMessage request,
            byte[]? bufferedContent,
            HttpAttemptTracker tracker)
        {
            Handler = handler;
            Request = request;
            BufferedContent = bufferedContent;
            Tracker = tracker;
        }

        internal ResilienceHandler Handler { get; }

        internal HttpRequestMessage Request { get; }

        internal byte[]? BufferedContent { get; }

        internal HttpAttemptTracker Tracker { get; }
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SendCoreAsync(request, cancellationToken);
    }

    /// <summary>
    /// Sends the request synchronously through the pipeline.
    /// </summary>
    /// <remarks>
    /// This override is mandatory, not optional. <see cref="DelegatingHandler.Send"/> forwards
    /// straight to the inner handler, so without it a caller using <c>HttpClient.Send</c> would
    /// silently bypass the entire resilience pipeline and believe it was protected.
    /// <para>
    /// Every strategy runs on its own synchronous path and each attempt calls
    /// <see cref="DelegatingHandler.Send"/>, so nothing here blocks on a task — which is why this
    /// is safe under a <see cref="SynchronizationContext"/>. The guarantees match the async path:
    /// discarded responses are disposed, <see cref="HttpRequestReplay"/> is honoured, and the
    /// context's request message is restored after each cloned attempt.
    /// </para>
    /// <para>
    /// Throws <see cref="NotSupportedException"/>, before anything is sent, when the pipeline
    /// cannot run synchronously without changing what it does — the standard hedging handler in
    /// parallel or latency mode. See <c>HttpPipelineFactory.SyncSendRefusal</c>.
    /// </para>
    /// </remarks>
    protected override HttpResponseMessage Send(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_syncSendRefusal?.Value is { } refusal)
        {
            throw new NotSupportedException(refusal);
        }

        byte[]? buffered = null;
        if (_replay == HttpRequestReplay.CloneRequest && request.Content is not null)
        {
            // Outside the pipeline for the same reason as the async path. Genuinely synchronous:
            // HttpContent.CopyTo calls the content's own SerializeToStream, which is exactly what
            // the socket handler's synchronous Send calls to transmit it. A content type without a
            // synchronous implementation therefore throws NotSupportedException here, as it would
            // have when sent without this handler.
            buffered = BufferContent(request.Content, cancellationToken);
        }

        var tracker = new HttpAttemptTracker(disposePreviousEagerly: _sequentialAttempts);
        var context = RentContext(request, cancellationToken);

        HttpResponseMessage? winner = null;
        try
        {
            var outcome = _pipeline.ExecuteOutcome(
                static (state, ctx) => state.Handler.SendAttempt(state, ctx),
                new SendState(this, request, buffered, tracker),
                context);

            winner = SelectWinner(outcome, request);
            return outcome.ThrowIfFailed();
        }
        finally
        {
            // Also covers strategies that throw rather than returning an outcome, which
            // ExecuteOutcome does not wrap — sync hedging's mode guard, for one.
            tracker.CloseAndDisposeAllExcept(winner);
            ResilienceContextPool.Shared.Return(context);
        }
    }

    private async Task<HttpResponseMessage> SendCoreAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        byte[]? buffered = null;
        if (_replay == HttpRequestReplay.CloneRequest && request.Content is not null)
        {
            // Buffered outside the pipeline deliberately: reading the caller's body is not an
            // attempt, so it should not consume the total timeout or be retried.
            buffered = await request.Content
                .ReadAsByteArrayAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        var tracker = new HttpAttemptTracker(disposePreviousEagerly: _sequentialAttempts);
        var context = RentContext(request, cancellationToken);

        HttpResponseMessage? winner = null;
        try
        {
            var outcome = await _pipeline.ExecuteOutcomeAsync(
                static (state, ctx) => state.Handler.SendAttemptAsync(state, ctx),
                new SendState(this, request, buffered, tracker),
                context).ConfigureAwait(false);

            winner = SelectWinner(outcome, request);
            return outcome.ThrowIfFailed();
        }
        finally
        {
            // Covers strategies that throw rather than returning an outcome, too —
            // ExecuteOutcomeAsync does not wrap those.
            tracker.CloseAndDisposeAllExcept(winner);

            // Reset() clears Properties, so the request does not outlive the call via the pool.
            ResilienceContextPool.Shared.Return(context);
        }
    }

    private async ValueTask<Outcome<HttpResponseMessage>> SendAttemptAsync(
        SendState state,
        ResilienceContext context)
    {
        if (!TryBeginAttempt(state, context, out var message, out var failed))
        {
            return failed;
        }

        try
        {
            // context.CancellationToken, not the caller's: an enclosing Timeout strategy replaces
            // it with its own linked token, which is how per-attempt timeouts actually bite.
            var response = await base
                .SendAsync(message, context.CancellationToken)
                .ConfigureAwait(context.ContinueOnCapturedContext);

            state.Tracker.Track(response);
            return Outcome<HttpResponseMessage>.FromResult(response);
        }
        catch (Exception ex)
        {
            // Returned as an outcome rather than rethrown, including OperationCanceledException:
            // the Timeout strategy inspects the outcome to decide whether a cancellation was its
            // own timeout or the caller's, and it cannot do that if the exception unwinds past it.
            return Outcome<HttpResponseMessage>.FromException(ex);
        }
        finally
        {
            EndAttempt(state, message, context);
        }
    }

    /// <summary>The synchronous twin of <see cref="SendAttemptAsync"/>; see its comments.</summary>
    private Outcome<HttpResponseMessage> SendAttempt(
        SendState state,
        ResilienceContext context)
    {
        if (!TryBeginAttempt(state, context, out var message, out var failed))
        {
            return failed;
        }

        try
        {
            var response = base.Send(message, context.CancellationToken);

            state.Tracker.Track(response);
            return Outcome<HttpResponseMessage>.FromResult(response);
        }
        catch (Exception ex)
        {
            return Outcome<HttpResponseMessage>.FromException(ex);
        }
        finally
        {
            EndAttempt(state, message, context);
        }
    }

    /// <summary>
    /// Rents the execution context and publishes the caller's request on it.
    /// </summary>
    private static ResilienceContext RentContext(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Rent rather than let the pipeline own the context: ExecuteOutcome(Async) is caller-owned,
        // and Rent(token) is the only way to set the execution's cancellation token.
        var context = ResilienceContextPool.Shared.Rent(cancellationToken);

        // The HTTP method, not the URI: bounded cardinality for the operation.key telemetry tag,
        // and interned so it costs nothing.
        context.OperationKey = request.Method.Method;
        context.Properties.Set(HttpResilienceKeys.RequestMessage, request);
        return context;
    }

    /// <summary>
    /// Returns the response the caller receives, or <see langword="null"/> if the outcome failed,
    /// re-pointing it at the caller's request.
    /// </summary>
    private static HttpResponseMessage? SelectWinner(
        Outcome<HttpResponseMessage> outcome,
        HttpRequestMessage request)
    {
        var winner = outcome.IsSuccess ? outcome.GetResultOrDefault() : null;

        // Point the winning response back at the original caller request. A retry may have
        // sent the last attempt via a clone, leaving RequestMessage referencing a disposed
        // message object after the attempt's finally block ran.
        if (winner is not null && !ReferenceEquals(winner.RequestMessage, request))
        {
            winner.RequestMessage = request;
        }

        return winner;
    }

    /// <summary>
    /// Starts an attempt, turning a failure to prepare its message — a throwing
    /// <see cref="HttpStandardHedgingOptions.RouteAttempt"/>, say — into that attempt's outcome
    /// rather than an exception that escapes the strategies.
    /// </summary>
    private bool TryBeginAttempt(
        SendState state,
        ResilienceContext context,
        out HttpRequestMessage message,
        out Outcome<HttpResponseMessage> failed)
    {
        try
        {
            message = BeginAttempt(state, context);
            failed = default;
            return true;
        }
        catch (Exception ex)
        {
            message = null!;
            failed = Outcome<HttpResponseMessage>.FromException(ex);
            return false;
        }
    }

    /// <summary>
    /// Starts an attempt and returns the message it sends.
    /// </summary>
    private HttpRequestMessage BeginAttempt(SendState state, ResilienceContext context)
    {
        // The call is load-bearing beyond the index: it triggers eager disposal of the previous
        // response.
        var attemptNumber = state.Tracker.BeginAttempt();

        // ReuseRequest reuses the original on EVERY attempt, not just the first. Cloning a
        // later attempt here would clone against a null buffered body — this mode never buffers —
        // and silently send an empty request, which is why the condition is on the mode alone.
        if (_replay == HttpRequestReplay.ReuseRequest)
        {
            context.Properties.Set(HttpResilienceKeys.RequestMessage, state.Request);
            return state.Request;
        }

        // Routed before cloning, so a throwing router leaves no clone behind. Never applied to
        // ReuseRequest, above: that would rewrite the caller's own request.
        var route = context.Properties.TryGetValue(HttpResilienceKeys.AttemptRouter, out var router) && router is not null
            ? Route(router, attemptNumber, state.Request)
            : null;

        var message = HttpRequestMessageCloner.Clone(state.Request, state.BufferedContent);
        if (route is not null)
        {
            message.RequestUri = route;
        }

        // Overwritten per attempt so GetRequestMessage() from a callback sees this attempt's
        // message rather than the first one's.
        context.Properties.Set(HttpResilienceKeys.RequestMessage, message);
        return message;
    }

    /// <summary>
    /// Asks <paramref name="router"/> for an attempt's URI, resolving a relative answer against the
    /// original request's URI.
    /// </summary>
    private static Uri? Route(Func<HttpRoutingArgs, Uri?> router, int attemptNumber, HttpRequestMessage request)
    {
        var uri = router(new HttpRoutingArgs(attemptNumber, request));
        if (uri is null || uri.IsAbsoluteUri)
        {
            return uri;
        }

        return request.RequestUri is { IsAbsoluteUri: true } original
            ? new Uri(original, uri)
            : throw new InvalidOperationException(
                $"RouteAttempt returned the relative URI '{uri}', but the request has no absolute " +
                "URI to resolve it against. Return an absolute URI.");
    }

    /// <summary>
    /// Ends an attempt: restores the caller's request on the context and disposes a clone.
    /// </summary>
    private static void EndAttempt(SendState state, HttpRequestMessage message, ResilienceContext context)
    {
        if (!ReferenceEquals(message, state.Request))
        {
            // Point the context back at the caller's live request BEFORE disposing the clone.
            // Strategy callbacks run after this returns — OnRetry fires between attempts — and
            // GetRequestMessage() would otherwise hand them a disposed message.
            context.Properties.Set(HttpResilienceKeys.RequestMessage, state.Request);

            // Disposes the clone and its ByteArrayContent; the shared body array is untouched.
            message.Dispose();
        }
    }

    /// <summary>
    /// Reads <paramref name="content"/> into a byte array synchronously.
    /// </summary>
    private static byte[] BufferContent(HttpContent content, CancellationToken cancellationToken)
    {
        // Pre-size when the length is known, and hand back the underlying array when it is
        // exactly full, so the common known-length body is copied once rather than twice.
        var length = content.Headers.ContentLength;
        using var buffer = length > 0 && length <= Array.MaxLength
            ? new MemoryStream((int)length.Value)
            : new MemoryStream();

        content.CopyTo(buffer, context: null, cancellationToken);

        return buffer.Length == buffer.Capacity ? buffer.GetBuffer() : buffer.ToArray();
    }
}
