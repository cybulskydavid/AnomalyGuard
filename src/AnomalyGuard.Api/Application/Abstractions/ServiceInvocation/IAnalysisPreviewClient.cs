using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

namespace AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;

/// <summary>Synchronous call to the worker's scoring: the caller waits for the answer.</summary>
public interface IAnalysisPreviewClient
{
    /// <exception cref="AnalysisWorkerUnavailableException">No usable answer, or none within the time limit.</exception>
    Task<PreviewAnalysisResponse> PreviewAsync(PreviewAnalysisRequest request, CancellationToken cancellationToken);
}

/// <summary>The worker gave no usable answer. Nothing is queued: the caller decides whether to try again.</summary>
public sealed class AnalysisWorkerUnavailableException(string message, bool timedOut, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>True when the time limit ran out, false when the call failed.</summary>
    public bool TimedOut { get; } = timedOut;
}
