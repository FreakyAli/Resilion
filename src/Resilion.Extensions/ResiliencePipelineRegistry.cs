using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace Resilion.Extensions;

/// <summary>
/// A thread-safe registry of named resilience pipelines. Pipelines are created lazily
/// on first access and cached for the lifetime of the registry.
/// </summary>
/// <typeparam name="TKey">The key type for pipeline lookup. Typically <see cref="string"/>.</typeparam>
/// <remarks>
/// A factory that throws is not cached permanently. The failure is remembered for one second,
/// during which <c>GetPipeline</c> rethrows the same exception without re-running the factory;
/// after that, the next <c>GetPipeline</c> runs the factory again. The window stops a factory that
/// always throws from being re-run on every call, while a transient failure — a dependency that
/// was not ready yet — heals on its own. <see cref="InvalidatePipeline(TKey)"/> clears a
/// remembered failure immediately.
/// </remarks>
public sealed class ResiliencePipelineRegistry<TKey> : IPipelineProvider<TKey>, IDisposable
    where TKey : notnull
{
    /// <summary>
    /// How long a failed build is remembered and rethrown before the factory is run again.
    /// </summary>
    internal static readonly TimeSpan FailedBuildRetryDelay = TimeSpan.FromSeconds(1);

    private readonly ConcurrentDictionary<TKey, CachedPipeline<Pipeline>> _pipelines = new();
    private readonly ConcurrentDictionary<(TKey, Type), CachedPipeline<object>> _typedPipelines = new();
    private readonly ConcurrentDictionary<TKey, Func<PipelineBuilder, PipelineBuilder>> _factories = new();
    private readonly ConcurrentDictionary<(TKey, Type), object> _typedFactories = new();
    private readonly ConcurrentBag<IDisposable> _reloadSubscriptions = [];
    private readonly IServiceProvider? _services;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates an empty registry.
    /// </summary>
    /// <remarks>
    /// A registry created this way has no <see cref="IServiceProvider"/>, so the
    /// <c>RegisterPipeline</c> overloads whose factory takes one throw. The registry that
    /// <c>AddResilienceServices</c> registers with dependency injection has one.
    /// </remarks>
    public ResiliencePipelineRegistry()
        : this(services: null, TimeProvider.System)
    {
    }

    /// <summary>
    /// Creates a registry bound to a service provider and a clock. Used by the DI registration,
    /// and by tests to substitute a fake clock; internal so neither becomes public API.
    /// </summary>
    /// <param name="services">
    /// The provider handed to factories registered with an <see cref="IServiceProvider"/>
    /// parameter, or <see langword="null"/> if the registry has none.
    /// </param>
    /// <param name="timeProvider">The clock that times the failed-build retry delay.</param>
    internal ResiliencePipelineRegistry(IServiceProvider? services, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _services = services;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Registers a factory for a named pipeline. The factory is invoked lazily on first access.
    /// </summary>
    /// <param name="key">The pipeline name.</param>
    /// <param name="configure">A delegate that configures the pipeline builder.</param>
    /// <exception cref="ArgumentException">A pipeline with the same key is already registered.</exception>
    public void RegisterPipeline(TKey key, Action<PipelineBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        if (!_factories.TryAdd(key, builder => { configure(builder); return builder; }))
        {
            throw new ArgumentException($"A pipeline with key '{key}' is already registered.", nameof(key));
        }
    }

    /// <summary>
    /// Registers a factory for a named typed pipeline.
    /// </summary>
    /// <typeparam name="TResult">The result type for the pipeline.</typeparam>
    /// <param name="key">The pipeline name.</param>
    /// <param name="configure">A delegate that configures the typed pipeline builder.</param>
    public void RegisterPipeline<TResult>(TKey key, Action<PipelineBuilder<TResult>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var compositeKey = (key, typeof(TResult));
        if (!_typedFactories.TryAdd(compositeKey, configure))
        {
            throw new ArgumentException(
                $"A pipeline with key '{key}' and result type '{typeof(TResult).Name}' is already registered.",
                nameof(key));
        }
    }

    /// <summary>
    /// Registers a factory for a named pipeline whose configuration needs services. The factory is
    /// invoked lazily on first access, and again on every rebuild.
    /// </summary>
    /// <param name="key">The pipeline name.</param>
    /// <param name="configure">
    /// A delegate that configures the pipeline builder. The <see cref="IServiceProvider"/> is the
    /// one the registry was resolved from — the <strong>root</strong> provider, for the registry
    /// that <c>AddResilienceServices</c> registers — so resolve singletons only: a scoped service
    /// resolved here would be captured by a pipeline that outlives every scope.
    /// </param>
    /// <exception cref="ArgumentException">A pipeline with the same key is already registered.</exception>
    /// <exception cref="InvalidOperationException">
    /// The registry has no service provider, because it was created with its public constructor
    /// rather than resolved from dependency injection.
    /// </exception>
    public void RegisterPipeline(TKey key, Action<PipelineBuilder, IServiceProvider> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var services = RequireServices(key);
        RegisterPipeline(key, builder => configure(builder, services));
    }

    /// <summary>
    /// Registers a factory for a named typed pipeline whose configuration needs services.
    /// </summary>
    /// <typeparam name="TResult">The result type for the pipeline.</typeparam>
    /// <param name="key">The pipeline name.</param>
    /// <param name="configure">
    /// A delegate that configures the typed pipeline builder. The <see cref="IServiceProvider"/>
    /// is the one the registry was resolved from; see
    /// <see cref="RegisterPipeline(TKey, Action{PipelineBuilder, IServiceProvider})"/>.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A pipeline with the same key and result type is already registered.
    /// </exception>
    /// <exception cref="InvalidOperationException">The registry has no service provider.</exception>
    public void RegisterPipeline<TResult>(TKey key, Action<PipelineBuilder<TResult>, IServiceProvider> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var services = RequireServices(key);
        RegisterPipeline<TResult>(key, builder => configure(builder, services));
    }

    /// <summary>
    /// Returns the registry's provider, or throws if it has none.
    /// </summary>
    /// <remarks>
    /// Checked at registration, not at build: whether a provider exists is fixed when the registry
    /// is constructed, so failing here puts the error on the line that caused it, instead of on the
    /// first <c>GetPipeline</c> — possibly much later, and disguised as a failed pipeline build.
    /// </remarks>
    private IServiceProvider RequireServices(TKey key)
        => _services ?? throw new InvalidOperationException(
            $"Cannot register pipeline '{key}' with a factory that takes an IServiceProvider: this " +
            "registry has no service provider. Resolve ResiliencePipelineRegistry from dependency " +
            "injection (AddResilienceServices), or use the overload without IServiceProvider and " +
            "capture what the factory needs in the delegate.");

    /// <summary>
    /// Gets or creates the pipeline registered under the specified key.
    /// </summary>
    /// <param name="key">The pipeline name.</param>
    /// <returns>The cached pipeline instance.</returns>
    /// <exception cref="KeyNotFoundException">No pipeline is registered with the specified key.</exception>
    public Pipeline GetPipeline(TKey key)
    {
        // Look the factory up before creating the cache entry, so an unknown key throws without
        // leaving an entry behind. A factory that throws is handled by the entry itself: it
        // rethrows that failure for FailedBuildRetryDelay, then runs the factory again.
        if (!_factories.TryGetValue(key, out var factory))
        {
            throw new KeyNotFoundException($"No pipeline registered with key '{key}'.");
        }

        var entry = _pipelines.GetOrAdd(key, _ => new CachedPipeline<Pipeline>(() =>
        {
            var builder = new PipelineBuilder { Name = key?.ToString() };
            factory(builder);
            return builder.Build();
        }, _timeProvider));

        return entry.GetValue();
    }

    /// <summary>
    /// Gets or creates the typed pipeline registered under the specified key.
    /// </summary>
    /// <typeparam name="TResult">The result type for the pipeline.</typeparam>
    /// <param name="key">The pipeline name.</param>
    /// <returns>The cached typed pipeline instance.</returns>
    public Pipeline<TResult> GetPipeline<TResult>(TKey key)
    {
        var compositeKey = (key, typeof(TResult));

        // Look the factory up before creating the cache entry, so an unknown key throws without
        // leaving an entry behind. A factory that throws is handled by the entry itself: it
        // rethrows that failure for FailedBuildRetryDelay, then runs the factory again.
        if (!_typedFactories.TryGetValue(compositeKey, out var factory))
        {
            throw new KeyNotFoundException(
                $"No pipeline registered with key '{key}' and result type '{typeof(TResult).Name}'.");
        }

        var entry = _typedPipelines.GetOrAdd(compositeKey, _ => new CachedPipeline<object>(() =>
        {
            var configure = (Action<PipelineBuilder<TResult>>)factory;
            var builder = new PipelineBuilder<TResult> { Name = key?.ToString() };
            configure(builder);
            return builder.Build();
        }, _timeProvider));

        return (Pipeline<TResult>)entry.GetValue();
    }

    /// <summary>
    /// Attempts to get a pipeline registered under the specified key.
    /// </summary>
    /// <param name="key">The pipeline name.</param>
    /// <param name="pipeline">The pipeline, if found.</param>
    /// <returns><c>true</c> if the pipeline exists; <c>false</c> otherwise.</returns>
    public bool TryGetPipeline(TKey key, out Pipeline? pipeline)
    {
        if (_factories.ContainsKey(key))
        {
            pipeline = GetPipeline(key);
            return true;
        }

        pipeline = null;
        return false;
    }

    /// <summary>
    /// Attempts to get the typed pipeline registered under the specified key and result type.
    /// </summary>
    /// <typeparam name="TResult">The pipeline's result type.</typeparam>
    /// <param name="key">The pipeline name.</param>
    /// <param name="pipeline">The pipeline, if found.</param>
    /// <returns><c>true</c> if the pipeline exists; <c>false</c> otherwise.</returns>
    /// <remarks>
    /// The typed counterpart of <see cref="TryGetPipeline(TKey, out Resilion.Pipeline?)"/>. Not on
    /// <see cref="IPipelineProvider{TKey}"/>: adding a member to a public interface would break
    /// external implementers, so the interface gains it in a future major version.
    /// </remarks>
    public bool TryGetPipeline<TResult>(TKey key, out Pipeline<TResult>? pipeline)
    {
        if (_typedFactories.ContainsKey((key, typeof(TResult))))
        {
            pipeline = GetPipeline<TResult>(key);
            return true;
        }

        pipeline = null;
        return false;
    }

    /// <summary>
    /// Gets or sets a callback invoked when an invalidation evicts a pipeline that had already
    /// been built.
    /// </summary>
    /// <remarks>
    /// The registry never disposes an evicted pipeline — see
    /// <see cref="PipelineReplacedArgs{TKey}"/> for why, and what your options are.
    /// </remarks>
    public Action<PipelineReplacedArgs<TKey>>? OnPipelineReplaced { get; set; }

    /// <summary>
    /// Drops the cached pipeline for <paramref name="key"/>, so the next
    /// <see cref="GetPipeline(TKey)"/> rebuilds it from its registered factory.
    /// </summary>
    /// <param name="key">The pipeline name.</param>
    /// <returns>
    /// <c>true</c> if a cached entry was removed — a built pipeline, or a failed build still on
    /// record; <c>false</c> if nothing was cached — either the key is unregistered, or its
    /// pipeline had not been resolved yet, in which case the next access already builds a current
    /// one.
    /// </returns>
    /// <remarks>
    /// The registered factory is untouched, which is what makes reload work: builders are
    /// single-use, and the factory constructs a fresh one on every build.
    /// <para>
    /// A failed build is cleared too, so the next access runs the factory immediately rather than
    /// waiting out the retry delay.
    /// </para>
    /// <para>
    /// In-flight executions complete on the old pipeline. It is immutable and the executing frame
    /// holds it on its own stack, so nothing tears.
    /// </para>
    /// <para>
    /// Eventually consistent: a concurrent invalidate and get can return a pipeline built from
    /// options that were current microseconds ago. Locking to prevent that would serialize every
    /// resolve for no practical gain.
    /// </para>
    /// </remarks>
    public bool InvalidatePipeline(TKey key)
    {
        if (!_pipelines.TryRemove(key, out var entry))
        {
            return false;
        }

        if (entry.TryGetBuiltValue(out var pipeline))
        {
            RaisePipelineReplaced(new PipelineReplacedArgs<TKey>(key, null, pipeline));
        }

        return true;
    }

    /// <summary>
    /// Drops the cached typed pipeline for <paramref name="key"/> and
    /// <typeparamref name="TResult"/>, so the next <see cref="GetPipeline{TResult}(TKey)"/>
    /// rebuilds it.
    /// </summary>
    /// <typeparam name="TResult">The pipeline's result type.</typeparam>
    /// <param name="key">The pipeline name.</param>
    /// <returns><c>true</c> if a cached entry was removed; <c>false</c> otherwise.</returns>
    /// <remarks>
    /// Typed pipelines are keyed by name <em>and</em> result type, so this affects only the entry
    /// for <typeparamref name="TResult"/>. Same semantics as
    /// <see cref="InvalidatePipeline(TKey)"/> otherwise.
    /// </remarks>
    public bool InvalidatePipeline<TResult>(TKey key)
    {
        var compositeKey = (key, typeof(TResult));
        if (!_typedPipelines.TryRemove(compositeKey, out var entry))
        {
            return false;
        }

        if (entry.TryGetBuiltValue(out var pipeline) && pipeline is IAsyncDisposable disposable)
        {
            RaisePipelineReplaced(new PipelineReplacedArgs<TKey>(key, typeof(TResult), disposable));
        }

        return true;
    }

    private void RaisePipelineReplaced(PipelineReplacedArgs<TKey> args)
    {
        try
        {
            OnPipelineReplaced?.Invoke(args);
        }
        catch (Exception ex)
        {
            // Prevent a callback exception from propagating into the options monitor's listener
            // loop and interrupting pipeline reload. Reported via Trace, not Debug: Debug.WriteLine
            // is [Conditional("DEBUG")] and compiled out of the shipped Release assembly, while
            // TRACE is defined in Release builds, so this reaches any configured trace listener.
            var resultType = args.ResultType?.FullName ?? "(non-generic)";
            System.Diagnostics.Trace.TraceError(
                $"[Resilion] OnPipelineReplaced callback threw for pipeline '{args.Key}' " +
                $"(result type {resultType}): {ex}");
        }
    }

    /// <summary>
    /// Takes ownership of a change-notification subscription, disposing it with the registry.
    /// </summary>
    internal void AddReloadSubscription(IDisposable subscription)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        _reloadSubscriptions.Add(subscription);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // Stop listening before disposing pipelines, so a change arriving mid-teardown cannot
        // rebuild a pipeline into a registry that is going away.
        while (_reloadSubscriptions.TryTake(out var subscription))
        {
            subscription.Dispose();
        }

        foreach (var entry in _pipelines.Values)
        {
            if (entry.TryGetBuiltValue(out var pipeline))
            {
                pipeline.Dispose();
            }
        }

        foreach (var entry in _typedPipelines.Values)
        {
            if (entry.TryGetBuiltValue(out var pipeline) && pipeline is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        _pipelines.Clear();
        _typedPipelines.Clear();
    }

    /// <summary>
    /// One cache slot: builds its pipeline at most once at a time, caches it on success, and
    /// remembers a failure for <see cref="FailedBuildRetryDelay"/>.
    /// </summary>
    /// <remarks>
    /// Replaces <see cref="Lazy{T}"/>, whose <see cref="LazyThreadSafetyMode.ExecutionAndPublication"/>
    /// mode caches a factory exception forever, and whose
    /// <see cref="LazyThreadSafetyMode.PublicationOnly"/> mode lets concurrent callers each build a
    /// pipeline and discard all but one — unacceptable while a pipeline can own a circuit breaker.
    /// This keeps the first mode's guarantee (the factory runs under a lock, so exactly one build is
    /// in flight and every concurrent caller gets its result) and changes only what happens on
    /// failure.
    /// <para>
    /// Within the delay, callers rethrow the stored failure through
    /// <see cref="ExceptionDispatchInfo"/>, so the original build's stack trace is preserved — the
    /// same instance, as <see cref="Lazy{T}"/> rethrew. After it, the next caller runs the factory
    /// again while the others wait on the lock, so a factory that always throws runs at most once
    /// per delay rather than once per call.
    /// </para>
    /// </remarks>
    private sealed class CachedPipeline<T>
        where T : class
    {
        private readonly object _gate = new();
        private readonly Func<T> _factory;
        private readonly TimeProvider _timeProvider;
        private volatile T? _value;

        // Guarded by _gate.
        private ExceptionDispatchInfo? _failure;
        private long _failedAtTimestamp;
        private bool _building;

        public CachedPipeline(Func<T> factory, TimeProvider timeProvider)
        {
            _factory = factory;
            _timeProvider = timeProvider;
        }

        public bool TryGetBuiltValue([NotNullWhen(true)] out T? value)
        {
            value = _value;
            return value is not null;
        }

        public T GetValue()
        {
            var value = _value;
            if (value is not null)
            {
                return value;
            }

            lock (_gate)
            {
                value = _value;
                if (value is not null)
                {
                    return value;
                }

                // Monitor is re-entrant, so a factory that resolves its own pipeline would
                // otherwise recurse until the stack overflows. Lazy<T> threw here too.
                if (_building)
                {
                    throw new InvalidOperationException(
                        "A pipeline factory attempted to resolve the pipeline it is building.");
                }

                if (_failure is not null
                    && _timeProvider.GetElapsedTime(_failedAtTimestamp) < FailedBuildRetryDelay)
                {
                    _failure.Throw();
                }

                _building = true;
                try
                {
                    value = _factory();
                    _failure = null;
                    _value = value;
                    return value;
                }
                catch (Exception ex)
                {
                    _failure = ExceptionDispatchInfo.Capture(ex);
                    _failedAtTimestamp = _timeProvider.GetTimestamp();
                    throw;
                }
                finally
                {
                    _building = false;
                }
            }
        }
    }
}
