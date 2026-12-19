using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AnomalyGuard.Api.Infrastructure.Serialization;

/// <summary>
/// Reads a money amount exactly and writes it in the format of its audience: <see cref="Contract"/> for
/// the messages between the services, <see cref="PublicApi"/> for the bodies of the public HTTP API.
/// </summary>
/// <remarks>
/// Nothing is rounded on the way in. decimal.Parse and Utf8JsonReader.GetDecimal round a value with more
/// digits than a decimal holds without telling, and the rounded value could pass every later check:
/// 9999999999999999.990000000000001 would become 9999999999999999.99. Such a value is rejected instead.
/// The raw text is checked, for strings and for JSON numbers alike.
/// </remarks>
internal sealed partial class MoneyJsonConverter : JsonConverter<decimal>
{
    /// <summary>A decimal holds every value of up to 28 significant digits and 28 decimal places exactly.</summary>
    private const int MaxDigits = 28;

    /// <summary>
    /// Between the services: written as a decimal string ("5400.00", scale kept), because many readers,
    /// Python's json module and JavaScript among them, read a JSON number as a binary double, which keeps
    /// only about 15 significant digits. Read as a plain decimal (no exponent, separators or whitespace),
    /// as a string or, for messages written before the contract change, as a JSON number.
    /// </summary>
    public static readonly MoneyJsonConverter Contract = new(writeAsString: true, allowExponent: false);

    /// <summary>
    /// The public API keeps money as JSON numbers, and reads any JSON number (exponent notation included,
    /// e.g. 123e-2) or a number in a string, as long as it is exact.
    /// </summary>
    public static readonly MoneyJsonConverter PublicApi = new(writeAsString: false, allowExponent: true);

    private readonly bool writeAsString;
    private readonly bool allowExponent;

    private MoneyJsonConverter(bool writeAsString, bool allowExponent)
    {
        this.writeAsString = writeAsString;
        this.allowExponent = allowExponent;
    }

    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString(),
            // The raw token, so its digits are checked before anything can round them.
            JsonTokenType.Number => Encoding.UTF8.GetString(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan),
            _ => null
        };

        var number = text is null ? Match.Empty : JsonNumber().Match(text);
        if (!number.Success || (!allowExponent && number.Groups["exponent"].Success))
            throw new InvalidValueException(allowExponent
                ? "A money amount must be a number such as 5400.00."
                : "A money amount must be a plain decimal such as \"5400.00\".");

        if (!FitsADecimal(number))
            throw new InvalidValueException(
                $"A money amount can have at most {MaxDigits} digits when written without an exponent; more could not be read exactly.");

        return decimal.Parse(text!, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
            CultureInfo.InvariantCulture);
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options)
    {
        if (writeAsString)
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
        else
            writer.WriteNumberValue(value);
    }

    /// <summary>
    /// The value is digits x 10^exponent. Zeros that only pad it (leading zeros, trailing zeros of the
    /// fraction or before an exponent) need not be held, so 1.2300e0 counts as 123 x 10^-2.
    /// </summary>
    private static bool FitsADecimal(Match number)
    {
        var fraction = number.Groups["fraction"].Value;
        var allDigits = (number.Groups["integer"].Value + fraction).TrimStart('0');
        var digits = allDigits.TrimEnd('0');
        if (digits.Length == 0)
            return true; // zero

        if (!long.TryParse(number.Groups["exponent"].Success ? number.Groups["exponent"].Value : "0",
                NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var exponent))
            return false; // an exponent this large is far beyond any decimal

        // Int128: an exponent near the limits of a long, plus the padding zeros, would overflow a long, and the
        // wrapped value passed both checks below (10e9223372036854775807 then failed decimal.Parse with an
        // OverflowException, a 500 instead of a 400).
        var adjusted = (Int128)exponent + allDigits.Length - digits.Length - fraction.Length;

        // Positive exponent: the trailing zeros are part of the integer. Negative: the decimal places.
        return digits.Length + Int128.Max(adjusted, 0) <= MaxDigits && -adjusted <= MaxDigits;
    }

    // The JSON number grammar, also allowing leading zeros, which a string may carry and which are exact.
    [GeneratedRegex(@"\A-?(?<integer>[0-9]+)(\.(?<fraction>[0-9]+))?([eE](?<exponent>[+-]?[0-9]+))?\z")]
    private static partial Regex JsonNumber();
}
