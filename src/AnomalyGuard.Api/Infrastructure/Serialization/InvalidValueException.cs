using System.Text.Json;

namespace AnomalyGuard.Api.Infrastructure.Serialization;

/// <summary>
/// A value one of our converters refuses. Its message is written for the client, unlike those of
/// System.Text.Json, which name internal .NET types.
/// </summary>
internal sealed class InvalidValueException(string message) : JsonException(message);
