using AnomalyGuard.Api.Application.Analyses.Contracts;

namespace AnomalyGuard.Api.Application.Abstractions.Messaging;

/// <summary>Sends analysis requests to the worker.</summary>
public interface IAnalysisRequestPublisher
{
    /// <summary>Hands the message to the broker; completes once the broker has accepted it.</summary>
    /// <exception cref="AnalysisRequestPublishException">The message was not accepted.</exception>
    Task PublishAsync(AnalysisRequestedV1 message, CancellationToken cancellationToken);
}

/// <summary>The broker did not accept a message, or could not be reached.</summary>
public sealed class AnalysisRequestPublishException(string message, Exception? innerException = null)
    : Exception(message, innerException);
