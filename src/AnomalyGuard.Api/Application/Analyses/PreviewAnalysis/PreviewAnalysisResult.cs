namespace AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

/// <summary>Outcomes of a preview; the endpoint maps each to an HTTP status.</summary>
public abstract record PreviewAnalysisResult
{
    private PreviewAnalysisResult() { }

    public sealed record Scored(PreviewAnalysisResponse Response) : PreviewAnalysisResult;

    public sealed record Invalid(string Reason) : PreviewAnalysisResult;

    /// <summary>The worker did not answer within the time limit.</summary>
    public sealed record WorkerTimedOut : PreviewAnalysisResult;

    /// <summary>The worker could not be reached, failed, or gave an answer that could not be read or used.</summary>
    public sealed record WorkerUnavailable(string Reason) : PreviewAnalysisResult;
}
