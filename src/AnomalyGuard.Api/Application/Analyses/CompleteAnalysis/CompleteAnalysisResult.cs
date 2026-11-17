namespace AnomalyGuard.Api.Application.Analyses.CompleteAnalysis;

/// <summary>Outcomes of storing an analysis result; the event endpoint maps each to a Dapr delivery status.</summary>
public abstract record CompleteAnalysisResult
{
    private CompleteAnalysisResult() { }

    public sealed record Completed : CompleteAnalysisResult;

    /// <summary>The result was stored before: a redelivery, acknowledged without a second insert.</summary>
    public sealed record AlreadyCompleted : CompleteAnalysisResult;

    /// <summary>The message can never be stored, so retrying it is pointless.</summary>
    public sealed record Rejected(string Reason) : CompleteAnalysisResult;
}
