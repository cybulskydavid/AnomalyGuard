using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnomalyGuard.Api.Infrastructure.Serialization;

/// <summary>
/// Reads a timestamp of the public API only if it says which offset it is in: "Z" or e.g. "+01:00".
/// </summary>
/// <remarks>
/// The default converter reads a timestamp without an offset in the server's own time zone, so the same
/// request would mean another moment on another machine.
/// </remarks>
internal sealed class TimestampJsonConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String
            || !reader.TryGetDateTimeOffset(out var value)
            || !HasOffset(reader.GetString()!))
            throw new InvalidValueException("A timestamp must be in ISO 8601 format with an offset, such as 2026-11-16T10:00:00Z.");

        return value;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);

    // Only after the "T": the date itself contains "-".
    private static bool HasOffset(string timestamp)
    {
        var time = timestamp.IndexOf('T');
        return time >= 0 && timestamp.AsSpan(time).IndexOfAny('Z', '+', '-') >= 0;
    }
}
