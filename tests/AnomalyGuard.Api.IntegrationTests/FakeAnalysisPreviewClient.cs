using AnomalyGuard.Api.Application.Abstractions.ServiceInvocation;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Stands in for the worker behind Dapr Service Invocation: answers, or fails as told.</summary>
public sealed class FakeAnalysisPreviewClient : IAnalysisPreviewClient
{
    public static readonly PreviewAnalysisResponse Anomaly = new(true, 2.0, "rules-v0", ["amount", "merchant"]);

    /// <summary>The answer returned when <see cref="Failure"/> is not set.</summary>
    public PreviewAnalysisResponse Answer { get; set; } = Anomaly;

    /// <summary>Thrown instead of answering when set, e.g. to simulate a worker that is down.</summary>
    public Exception? Failure { get; set; }

    public PreviewAnalysisRequest? LastRequest { get; private set; }

    public Task<PreviewAnalysisResponse> PreviewAsync(PreviewAnalysisRequest request, CancellationToken cancellationToken)
    {
        LastRequest = request;
        return Failure is null ? Task.FromResult(Answer) : Task.FromException<PreviewAnalysisResponse>(Failure);
    }
}
