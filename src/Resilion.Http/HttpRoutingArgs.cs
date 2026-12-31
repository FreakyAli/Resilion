using System.Net.Http;

namespace Resilion.Http;

/// <summary>
/// Describes the attempt <see cref="HttpStandardHedgingOptions.RouteAttempt"/> is choosing a URI
/// for.
/// </summary>
public readonly struct HttpRoutingArgs
{
    internal HttpRoutingArgs(int attemptNumber, HttpRequestMessage request)
    {
        AttemptNumber = attemptNumber;
        Request = request;
    }

    /// <summary>
    /// Gets the 0-based number of the attempt: 0 is the primary request, 1 the first hedge, and so
    /// on, in the order attempts begin.
    /// </summary>
    public int AttemptNumber { get; }

    /// <summary>
    /// Gets the caller's original request. Read it; do not change it, since every attempt is cloned
    /// from it.
    /// </summary>
    public HttpRequestMessage Request { get; }
}
