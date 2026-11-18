using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

namespace AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;

/// <summary>Synchronous call to the worker's scoring: the caller waits for the answer.</summary>
public interface IAnalysisPreviewClient
{
    /// <returns>The answer as read; its values are checked by the caller, not here.</returns>
    /// <exception cref="AnalysisWorkerUnavailableException">No readable answer, or none within the time limit.</exception>
    Task<PreviewAnalysisResponse> PreviewAsync(PreviewAnalysisRequest request, CancellationToken cancellationToken);
}
