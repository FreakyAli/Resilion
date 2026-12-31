using Resilion.Internal;

namespace Resilion;

/// <summary>
/// The shared body of the four entry points that run on a caller-owned context:
/// <c>ExecuteOutcomeAsync</c> and <c>ExecuteOutcome</c> on <see cref="Pipeline"/> and
/// <see cref="Pipeline{TResult}"/>.
/// </summary>
/// <remarks>
/// Each stamps its pipeline's name and telemetry onto the context. When the context is already
/// in the middle of another execution — a pipeline callback running a second pipeline with the
/// context it was given — that would otherwise leave the inner pipeline's identity on the context
/// for the rest of the outer execution, so the outer pipeline's later events would carry the inner
/// name and go to the inner listeners. A nested call therefore restores the outer identity when it
/// completes. An occupied <see cref="ResilienceContext.ChainTerminal"/> is the sign of nesting; it
/// can also be left over from an earlier call that suspended, and restoring then is merely
/// unnecessary.
/// <para>
/// The outermost call does not restore: nothing on the context is running to need it, and the
/// common caller — <c>Resilion.Http</c>'s handler — returns the context to the pool straight after.
/// So restoring after an asynchronous completion, which needs an async wrapper and allocates, is
/// paid only by a nested call whose identity differs and that suspends.
/// </para>
/// </remarks>
internal static class CallerOwnedExecution
{
    internal static ValueTask<Outcome<TResult>> RunAsync<TResult>(
        PipelineComponent component,
        Func<ResilienceContext, ValueTask<Outcome<TResult>>> terminal,
        ResilienceContext context,
        string? name,
        PipelineTelemetry? telemetry)
    {
        if (context.ChainTerminal is null)
        {
            context.PipelineName = name;
            context.Telemetry = telemetry;

            // Release the terminal slot when this call took it and finished synchronously. If it
            // suspended, the slot is left set; a later execution on this context then sees it
            // occupied and takes the closure-based chain — correct, just without the #4 saving.
            var task = PipelineComponent.RunAsync(component, terminal, context);
            if (task.IsCompleted)
            {
                context.ChainTerminal = null;
            }

            return task;
        }

        var previousName = context.PipelineName;
        var previousTelemetry = context.Telemetry;
        if (ReferenceEquals(previousTelemetry, telemetry) && string.Equals(previousName, name, StringComparison.Ordinal))
        {
            return PipelineComponent.RunAsync(component, terminal, context);
        }

        context.PipelineName = name;
        context.Telemetry = telemetry;

        ValueTask<Outcome<TResult>> inner;
        try
        {
            inner = PipelineComponent.RunAsync(component, terminal, context);
        }
        catch
        {
            Restore(context, previousName, previousTelemetry);
            throw;
        }

        if (inner.IsCompleted)
        {
            Restore(context, previousName, previousTelemetry);
            return inner;
        }

        return RestoreAfter(inner, context, previousName, previousTelemetry);
    }

    internal static Outcome<TResult> Run<TResult>(
        PipelineComponent component,
        Func<ResilienceContext, Outcome<TResult>> terminal,
        ResilienceContext context,
        string? name,
        PipelineTelemetry? telemetry)
    {
        var nested = context.ChainTerminal is not null;
        var previousName = context.PipelineName;
        var previousTelemetry = context.Telemetry;
        context.PipelineName = name;
        context.Telemetry = telemetry;

        // Marked synchronous like Execute's pooled context, but restored afterwards: this context
        // is caller-owned and may be handed to ExecuteOutcomeAsync next without a pool round trip.
        var wasSynchronous = context.IsSynchronous;
        context.IsSynchronous = true;
        try
        {
            return PipelineComponent.Run(component, terminal, context);
        }
        finally
        {
            context.IsSynchronous = wasSynchronous;
            if (nested)
            {
                Restore(context, previousName, previousTelemetry);
            }
            else
            {
                context.ChainTerminal = null;
            }
        }
    }

    private static async ValueTask<Outcome<TResult>> RestoreAfter<TResult>(
        ValueTask<Outcome<TResult>> inner,
        ResilienceContext context,
        string? previousName,
        PipelineTelemetry? previousTelemetry)
    {
        try
        {
            return await inner.ConfigureAwait(false);
        }
        finally
        {
            Restore(context, previousName, previousTelemetry);
        }
    }

    private static void Restore(ResilienceContext context, string? name, PipelineTelemetry? telemetry)
    {
        context.PipelineName = name;
        context.Telemetry = telemetry;
    }
}
