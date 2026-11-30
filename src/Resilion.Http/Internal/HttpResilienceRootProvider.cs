namespace Resilion.Http.Internal;

/// <summary>
/// Captures the root <see cref="IServiceProvider"/> for the handler factory, which runs in a
/// scope but must resolve the request-replay mode — running the caller's configure delegate — from
/// the root, and keys its replay cache by it.
/// </summary>
/// <remarks>
/// <see cref="System.Net.Http.IHttpClientFactory"/> builds handler chains inside a dedicated scope
/// whose lifetime is the handler's — roughly two minutes by default. Capturing that provider in a
/// singleton pipeline would be a captive dependency that outlives its scope. Registering this as a
/// singleton means it is activated in the root scope, so the provider it receives is the root one.
/// </remarks>
internal sealed class HttpResilienceRootProvider
{
    // Public, though the type is internal: the DI container activates by reflection and requires
    // a public constructor. Internal visibility of the type is what keeps this off the public API.
    public HttpResilienceRootProvider(IServiceProvider services) => Services = services;

    internal IServiceProvider Services { get; }
}

/// <summary>
/// Marks a pipeline key as already claimed, so a duplicate registration is caught at registration
/// time rather than surfacing later as a confusing failure from the registry.
/// </summary>
internal sealed class ResilionHttpPipelineMarker
{
    internal ResilionHttpPipelineMarker(string pipelineKey) => PipelineKey = pipelineKey;

    internal string PipelineKey { get; }
}
