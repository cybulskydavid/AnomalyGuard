using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

namespace AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;

/// <summary>Synchronous call to the worker's scoring: the caller waits for the answer.</summary>
public interface IAnalysisPreviewClient
{
    /// <exception cref="AnalysisWorkerUnavailableException">No usable answer, or none within the time limit.</exception>
    Task<PreviewAnalysisResponse> PreviewAsync(PreviewAnalysisRequest request, CancellationToken cancellationToken);
}
