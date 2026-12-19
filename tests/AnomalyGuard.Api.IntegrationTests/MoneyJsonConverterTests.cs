using System.Globalization;
using System.Text.Json;
using AnomalyGuard.Api.Infrastructure.Serialization;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Where the exact reading of money stops: pure, without HTTP or a database.</summary>
public sealed class MoneyJsonConverterTests
{
    private sealed record Money(decimal Amount);

    private static readonly JsonSerializerOptions PublicApi = new(JsonSerializerDefaults.Web)
    {
        Converters = { MoneyJsonConverter.PublicApi }
    };

    private static decimal Read(string literal, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize<Money>($$"""{"amount": {{literal}}}""", options)!.Amount;

    [Theory]
    [InlineData("1234567890123456789012345678", "1234567890123456789012345678")] // 28 digits
    [InlineData("1e27", "1000000000000000000000000000")]                           // 28 digits in all
    [InlineData("1e-28", "0.0000000000000000000000000001")]                         // 28 decimal places
    [InlineData("\"000.10\"", "0.10")]                                              // leading zeros, which only a string may carry
    [InlineData("1.2300e0", "1.2300")]                                              // so are padding zeros
    [InlineData("0e-400", "0")]                                                     // zero, however written
    public void Amount_within_what_a_decimal_holds_is_read_exactly(string literal, string expected)
    {
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), Read(literal, PublicApi));
    }

    [Theory]
    [InlineData("12345678901234567890123456789")] // 29 digits
    [InlineData("1e28")]                          // 29 digits in all
    [InlineData("1e-29")]                         // 29 decimal places: would become 0
    [InlineData("1e9999999999999999999")]         // an exponent beyond a long
    [InlineData("10e9223372036854775807")]        // the largest long, plus a padding zero: used to overflow into a 500
    [InlineData("1e9223372036854775807")]
    [InlineData("1.5e-9223372036854775808")]      // the smallest long, minus a decimal place: used to read as 0
    [InlineData("1e-9223372036854775808")]
    public void Amount_a_decimal_cannot_hold_exactly_is_rejected_as_json(string literal)
    {
        // A JsonException, which the API answers with a 400; any other exception would be a 500.
        Assert.ThrowsAny<JsonException>(() => Read(literal, PublicApi));
    }

    [Fact]
    public void Contract_reads_no_exponent()
    {
        Assert.ThrowsAny<JsonException>(() => Read("123e-2", ContractJson.Options));
    }
}
