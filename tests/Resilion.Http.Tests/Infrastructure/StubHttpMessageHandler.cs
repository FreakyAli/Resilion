using System.Net;
using System.Net.Http;

namespace Resilion.Http.Tests;

/// <summary>
/// A primary handler standing in for the network: it records every request it is asked to send and
/// answers from a caller-supplied delegate.
/// </summary>
internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> _responder;
    private readonly List<HttpRequestMessage> _requests = [];
    private int _sends;

    internal StubHttpMessageHandler(
        Func<HttpRequestMessage, int, CancellationToken, Task<HttpResponseMessage>> responder)
        => _responder = responder;

    /// <summary>Answers with the given status codes in order, repeating the last one.</summary>
    internal static StubHttpMessageHandler WithStatuses(params HttpStatusCode[] statuses)
        => new((_, attempt, _) => Task.FromResult(
            new HttpResponseMessage(statuses[Math.Min(attempt, statuses.Length - 1)])));

    internal int Sends => Volatile.Read(ref _sends);

    /// <summary>Every request instance the handler was asked to send, in order.</summary>
    internal IReadOnlyList<HttpRequestMessage> Requests
    {
        get { lock (_requests) { return _requests.ToList(); } }
    }

    /// <summary>How many of <see cref="Sends"/> arrived through the synchronous <c>Send</c>.</summary>
    internal int SyncSends => Volatile.Read(ref _syncSends);

    private int _syncSends;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        var attempt = Interlocked.Increment(ref _sends) - 1;
        lock (_requests) { _requests.Add(request); }
        return _responder(request, attempt, cancellationToken);
    }

    /// <summary>
    /// The synchronous entry point <c>HttpClient.Send</c> reaches. Without this override the base
    /// class throws <see cref="NotSupportedException"/>, as a real handler with no sync path would.
    /// </summary>
    /// <remarks>
    /// Blocks on the responder, which is fine for a test double: sync tests use responders that
    /// complete synchronously, or block on the cancellation token directly.
    /// </remarks>
    protected override HttpResponseMessage Send(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _syncSends);
        return SendAsync(request, cancellationToken).GetAwaiter().GetResult();
    }
}
