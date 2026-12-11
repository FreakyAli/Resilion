namespace Resilion;

/// <summary>
/// Represents a fallback action that produces a substitute result. Supports three forms
/// via implicit conversion: a constant value, a synchronous factory, or an async factory.
/// </summary>
/// <typeparam name="TResult">The result type.</typeparam>
/// <example>
/// <code>
/// // Constant value — simplest case
/// FallbackAction = "default"
///
/// // Sync factory — compute from the failure. A bare lambda does not convert to a struct
/// // (CS1660), so go through From, whose parameter is a delegate.
/// FallbackAction = FallbackAction&lt;string&gt;.From(ctx => ComputeDefault(ctx.Exception))
///
/// // Async factory — call a cache or secondary service
/// FallbackAction = FallbackAction&lt;string&gt;.FromAsync(async ctx => await cache.GetAsync("fallback-key"))
///
/// // A typed delegate variable still converts implicitly, as before.
/// Func&lt;FallbackContext&lt;string&gt;, string&gt; compute = ctx => "default";
/// FallbackAction = compute
/// </code>
/// </example>
public readonly struct FallbackAction<TResult>
{
    private readonly TResult? _value;
    private readonly Func<FallbackContext<TResult>, TResult>? _syncFactory;
    private readonly Func<FallbackContext<TResult>, ValueTask<TResult>>? _asyncFactory;
    private readonly FallbackKind _kind;

    private FallbackAction(TResult? value, Func<FallbackContext<TResult>, TResult>? syncFactory,
        Func<FallbackContext<TResult>, ValueTask<TResult>>? asyncFactory, FallbackKind kind)
    {
        _value = value;
        _syncFactory = syncFactory;
        _asyncFactory = asyncFactory;
        _kind = kind;
    }

    /// <summary>
    /// Gets a value indicating whether this action has been assigned.
    /// </summary>
    public bool HasValue => _kind != FallbackKind.None;

    /// <summary>
    /// Produces the fallback result asynchronously.
    /// </summary>
    internal async ValueTask<TResult> ExecuteAsync(FallbackContext<TResult> context)
    {
        return _kind switch
        {
            FallbackKind.Constant => _value!,
            FallbackKind.Sync => _syncFactory!(context),
            FallbackKind.Async => await _asyncFactory!(context).ConfigureAwait(false),
            _ => throw new InvalidOperationException("FallbackAction has not been configured."),
        };
    }

    /// <summary>
    /// Produces the fallback result synchronously.
    /// </summary>
    internal TResult Execute(FallbackContext<TResult> context)
    {
        if (_kind == FallbackKind.Async)
        {
            // Inline on the calling thread with the SynchronizationContext cleared, so a factory
            // that completes synchronously never leaves this thread; see SyncOverAsync.
            return Internal.SyncOverAsync.Run(_asyncFactory!, context);
        }

        return _kind switch
        {
            FallbackKind.Constant => _value!,
            FallbackKind.Sync => _syncFactory!(context),
            _ => throw new InvalidOperationException("FallbackAction has not been configured."),
        };
    }

    /// <summary>
    /// Creates a fallback action from a synchronous factory, accepting a bare lambda.
    /// </summary>
    /// <param name="factory">Computes the fallback result from the failure.</param>
    /// <returns>The fallback action.</returns>
    /// <remarks>
    /// Exists because a lambda cannot convert to a struct (<c>CS1660</c>): assigning
    /// <c>FallbackAction = ctx =&gt; …</c> directly does not compile, but
    /// <c>FallbackAction = FallbackAction&lt;string&gt;.From(ctx =&gt; …)</c> does, since the
    /// lambda's target is now this method's delegate parameter.
    /// </remarks>
    public static FallbackAction<TResult> From(Func<FallbackContext<TResult>, TResult> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return new(default, factory, null, FallbackKind.Sync);
    }

    /// <summary>
    /// Creates a fallback action from an asynchronous factory, accepting a bare lambda.
    /// </summary>
    /// <param name="factory">Computes the fallback result from the failure.</param>
    /// <returns>The fallback action.</returns>
    /// <remarks>
    /// A separate name from <see cref="From"/> so an <c>async</c> lambda can never be ambiguous
    /// between the two. See <see cref="From"/> for why these exist.
    /// </remarks>
    public static FallbackAction<TResult> FromAsync(Func<FallbackContext<TResult>, ValueTask<TResult>> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return new(default, null, factory, FallbackKind.Async);
    }

    /// <summary>
    /// Implicitly converts a constant value to a <see cref="FallbackAction{TResult}"/>.
    /// </summary>
    public static implicit operator FallbackAction<TResult>(TResult value)
        => new(value, null, null, FallbackKind.Constant);

    /// <summary>
    /// Implicitly converts a synchronous factory to a <see cref="FallbackAction{TResult}"/>.
    /// </summary>
    public static implicit operator FallbackAction<TResult>(Func<FallbackContext<TResult>, TResult> factory)
        => new(default, factory, null, FallbackKind.Sync);

    /// <summary>
    /// Implicitly converts an async factory to a <see cref="FallbackAction{TResult}"/>.
    /// </summary>
    public static implicit operator FallbackAction<TResult>(Func<FallbackContext<TResult>, ValueTask<TResult>> factory)
        => new(default, null, factory, FallbackKind.Async);

    private enum FallbackKind : byte
    {
        None,
        Constant,
        Sync,
        Async,
    }
}

/// <summary>
/// Context provided to fallback action factories, containing information about the failure.
/// </summary>
/// <typeparam name="TResult">The result type.</typeparam>
/// <param name="Outcome">The failed outcome that triggered the fallback.</param>
/// <param name="Context">The execution context.</param>
public readonly record struct FallbackContext<TResult>(
    Outcome<TResult> Outcome,
    ResilienceContext Context)
{
    /// <summary>
    /// Gets the exception from the failed outcome, if any.
    /// </summary>
    public Exception? Exception => Outcome.Exception;
}
