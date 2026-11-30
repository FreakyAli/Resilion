using System.Net;
using System.Net.Http;
using System.Threading.RateLimiting;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Microsoft.Extensions.DependencyInjection;
using Resilion.RateLimiting;

namespace Resilion.Benchmarks;

/// <summary>
/// future-plans #4's decision benchmark: the standard handlers against a bare client when every
/// call costs ~1 ms of simulated backend latency, sequentially and with 64 calls in flight.
/// </summary>
/// <remarks>
/// The rule, fixed before measuring and <em>relative to the bare-client control</em>: pursue the
/// pre-composed delegate chain if (1) Resilion is &gt;= 3% slower than Polly, (2) Resilion's Gen0
/// rate exceeds the bare client's by more than 2×, or (3) there is sustained Gen1/Gen2 activity
/// attributable to the pipeline. Pipeline shapes match <see cref="HttpResilienceHandlerBenchmarks"/>
/// exactly (five strategies on both arms, a 1000-permit limiter, retry present but not firing).
/// <para>
/// Sequential and concurrent rows are separate categories with their own baseline, so a
/// concurrent row's ratio is against the bare client at the same concurrency.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class HttpLatencyBenchmarks
{
    private const string Endpoint = "https://benchmark.invalid/data";
    private const int InFlight = 64;

    private ServiceProvider _bareProvider = null!, _resilionProvider = null!, _pollyProvider = null!;
    private HttpClient _bare = null!, _resilion = null!, _polly = null!;

    /// <summary>~1 ms of simulated backend latency per call, identical in every arm.</summary>
    private sealed class SlowEchoHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    [GlobalSetup]
    public void Setup()
    {
        var bare = new ServiceCollection();
        bare.AddHttpClient("bench")
            .ConfigurePrimaryHttpMessageHandler(() => new SlowEchoHandler())
            .ConfigureHttpClient(c => c.Timeout = Timeout.InfiniteTimeSpan);
        _bareProvider = bare.BuildServiceProvider();

        var resilion = new ServiceCollection();
        resilion.AddSingleton(new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = 1000, QueueLimit = 0 }));
        resilion.AddHttpClient("bench")
            .ConfigurePrimaryHttpMessageHandler(() => new SlowEchoHandler())
            .ConfigureHttpClient(c => c.Timeout = Timeout.InfiniteTimeSpan)
            .AddStandardResilienceHandler((o, sp) =>
            {
                o.RateLimiter = new RateLimiterStrategyOptions { RateLimiter = sp.GetRequiredService<ConcurrencyLimiter>() };
                o.Retry = o.Retry with { MaxRetryAttempts = 1, Delay = RetryDelay.None, UseJitter = false };
                o.CircuitBreaker = o.CircuitBreaker with { FailureRatioThreshold = 1.0 };
            });
        _resilionProvider = resilion.BuildServiceProvider();

        var polly = new ServiceCollection();
        polly.AddHttpClient("bench")
            .ConfigurePrimaryHttpMessageHandler(() => new SlowEchoHandler())
            .AddStandardResilienceHandler(o =>
            {
                o.Retry.MaxRetryAttempts = 1;
                o.Retry.Delay = TimeSpan.Zero;
                o.Retry.UseJitter = false;
                o.Retry.BackoffType = Polly.DelayBackoffType.Constant;
                o.CircuitBreaker.FailureRatio = 1.0;
            });
        _pollyProvider = polly.BuildServiceProvider();

        _bare = _bareProvider.GetRequiredService<IHttpClientFactory>().CreateClient("bench");
        _resilion = _resilionProvider.GetRequiredService<IHttpClientFactory>().CreateClient("bench");
        _polly = _pollyProvider.GetRequiredService<IHttpClientFactory>().CreateClient("bench");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _bareProvider.Dispose();
        _resilionProvider.Dispose();
        _pollyProvider.Dispose();
    }

    private static async Task<int> SendAsync(HttpClient client)
    {
        using var response = await client.GetAsync(Endpoint, HttpCompletionOption.ResponseHeadersRead);
        return (int)response.StatusCode;
    }

    private static async Task Concurrent(HttpClient client)
    {
        var tasks = new Task<int>[InFlight];
        for (var i = 0; i < InFlight; i++)
        {
            tasks[i] = SendAsync(client);
        }

        await Task.WhenAll(tasks);
    }

    // ── Sequential: one call at a time ───────────────────────────

    [Benchmark(Baseline = true)]
    [BenchmarkCategory("Sequential")]
    public Task<int> Bare_Sequential() => SendAsync(_bare);

    [Benchmark]
    [BenchmarkCategory("Sequential")]
    public Task<int> Resilion_Sequential() => SendAsync(_resilion);

    [Benchmark]
    [BenchmarkCategory("Sequential")]
    public Task<int> Polly_Sequential() => SendAsync(_polly);

    // ── 64 in flight: allocation pressure as a server actually sees it ──

    [Benchmark(Baseline = true, OperationsPerInvoke = InFlight)]
    [BenchmarkCategory("Concurrent64")]
    public Task Bare_Concurrent64() => Concurrent(_bare);

    [Benchmark(OperationsPerInvoke = InFlight)]
    [BenchmarkCategory("Concurrent64")]
    public Task Resilion_Concurrent64() => Concurrent(_resilion);

    [Benchmark(OperationsPerInvoke = InFlight)]
    [BenchmarkCategory("Concurrent64")]
    public Task Polly_Concurrent64() => Concurrent(_polly);
}
