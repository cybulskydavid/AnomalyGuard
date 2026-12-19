using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AnomalyGuard.Api.Infrastructure.Serialization;

/// <summary>
/// Reads a timestamp of the public API only if it is a complete RFC 3339 date-time, as the OpenAPI document
/// says: with seconds, and with an offset, "Z" or e.g. "+01:00".
/// </summary>
/// <remarks>
/// The default converter reads a timestamp without an offset in the server's own time zone, so the same
/// request would mean another moment on another machine. It also takes "12:00Z" and the offset "+01".
/// </remarks>
internal sealed partial class TimestampJsonConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String
            || !reader.TryGetDateTimeOffset(out var value)
            || !CompleteTime().IsMatch(reader.GetString()!))
            throw new InvalidValueException("A timestamp must be a full date and time with an offset, such as 2026-11-16T10:00:00Z.");

        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);

    // Only the shape that the reader leaves open; it has already checked the values.
    [GeneratedRegex(@"T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]+)?(Z|[+-][0-9]{2}:[0-9]{2})\z")]
    private static partial Regex CompleteTime();
}
