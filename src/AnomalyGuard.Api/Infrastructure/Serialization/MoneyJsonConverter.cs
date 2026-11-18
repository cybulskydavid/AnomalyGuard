using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AnomalyGuard.Api.Infrastructure.Serialization;

/// <summary>
/// Writes a money amount as a decimal string ("5400.00", scale kept). A JSON number is exact in .NET, but
/// many readers, Python's json module and JavaScript among them, read it as a binary double, which keeps
/// only about 15 significant digits: the largest accepted amount, 9999999999999999.99, would arrive as
/// 10000000000000000. A string is read exactly by any of them.
/// </summary>
/// <remarks>
/// Reading accepts a plain decimal (optional minus sign, digits, optional fraction; no exponent,
/// separators or whitespace), as a string or as a JSON number. A number is what messages written before
/// the contract change carry, and what a client of the public preview endpoint may send.
/// <para>
/// Nothing is rounded on the way in: an amount with more digits than <see cref="MaxDigits"/> is rejected.
/// decimal.Parse and Utf8JsonReader.GetDecimal would round it without telling, and the rounded value
/// could pass every later check (9999999999999999.990000000000001 would become 9999999999999999.99).
/// </para>
/// </remarks>
internal sealed partial class MoneyJsonConverter : JsonConverter<decimal>
{
    /// <summary>A decimal holds every value of up to 28 digits, up to 28 of them after the point, exactly.</summary>
    private const int MaxDigits = 28;

    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            // The raw token, so its digits are checked before anything can round them.
            JsonTokenType.Number => Encoding.UTF8.GetString(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan),
            _ => null
        };

        if (text is null || !PlainDecimal().IsMatch(text))
            throw new JsonException("A money amount must be a plain decimal such as \"5400.00\".");

        var point = text.IndexOf('.');
        var decimalPlaces = point < 0 ? 0 : text.Length - point - 1;
        var significantDigits = text.Replace("-", "").Replace(".", "").TrimStart('0').Length;
        if (significantDigits > MaxDigits || decimalPlaces > MaxDigits)
            throw new JsonException($"A money amount can have at most {MaxDigits} digits; more could not be read exactly.");

        return decimal.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));

    [GeneratedRegex(@"\A-?[0-9]+(\.[0-9]+)?\z")]
    private static partial Regex PlainDecimal();
}
