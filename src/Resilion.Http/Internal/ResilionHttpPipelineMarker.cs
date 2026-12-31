namespace Resilion.Http.Internal;

/// <summary>
/// Marks a pipeline key as already claimed, so a duplicate registration is caught at registration
/// time rather than surfacing later as a confusing failure from the registry.
/// </summary>
internal sealed class ResilionHttpPipelineMarker
{
    internal ResilionHttpPipelineMarker(string pipelineKey) => PipelineKey = pipelineKey;

    internal string PipelineKey { get; }
}
