namespace AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;

/// <summary>The worker gave no usable answer. Nothing is queued: the caller decides whether to try again.</summary>
public sealed class AnalysisWorkerUnavailableException(string message, bool timedOut, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>True when the time limit ran out, false when the call failed.</summary>
    public bool TimedOut { get; } = timedOut;
}
