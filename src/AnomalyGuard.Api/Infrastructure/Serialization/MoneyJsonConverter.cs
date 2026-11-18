using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AnomalyGuard.Api.Infrastructure.Serialization;

/// <summary>
/// Writes a money amount as a decimal string ("5400.00", scale kept). A JSON number is exact in .NET, but
/// many readers, Python's json module and JavaScript among them, read it as a binary double, which keeps
/// only about 15 significant digits: the largest accepted amount, 9999999999999999.99, would arrive as
/// 10000000000000000. A string is read exactly by any of them.
/// </summary>
/// <remarks>
/// Reading accepts a plain decimal string (optional minus sign, digits, optional fraction; no exponent,
/// separators or whitespace) and also a JSON number. A number is what messages written before the
/// contract change carry, and what a client of the public preview endpoint may send; .NET reads it exactly.
/// </remarks>
internal sealed class MoneyJsonConverter : JsonConverter<decimal>
{
    private const NumberStyles PlainDecimal = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number)
            return reader.GetDecimal();

        if (reader.TokenType == JsonTokenType.String
            && decimal.TryParse(reader.GetString(), PlainDecimal, CultureInfo.InvariantCulture, out var amount))
            return amount;

        throw new JsonException("A money amount must be a decimal string such as \"5400.00\".");
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
}
