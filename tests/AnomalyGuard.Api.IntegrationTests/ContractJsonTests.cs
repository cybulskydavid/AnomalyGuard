using System.Text.Json;
using AnomalyGuard.Api.Application.Analyses.PreviewAnalysis;
using AnomalyGuard.Api.Domain.Transactions;
using AnomalyGuard.Api.Infrastructure.Serialization;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>Money in the inter-service contracts: written as a decimal string, read exactly.</summary>
public sealed class ContractJsonTests
{
    private static string MedianJson(decimal median) =>
        JsonSerializer.SerializeToElement(new PreviewAnalysisRequest.ProfileData(median, 3.2), ContractJson.Options)
            .GetProperty("medianAmount").GetRawText();

    private static PreviewAnalysisRequest.ProfileData Read(string medianLiteral) =>
        JsonSerializer.Deserialize<PreviewAnalysisRequest.ProfileData>(
            $$"""{"medianAmount": {{medianLiteral}}, "averageDailyTransactions": 3.2}""", ContractJson.Options)!;

    [Theory]
    [InlineData("5400.00", "\"5400.00\"")] // the scale is kept: two decimal places stay two
    [InlineData("120", "\"120\"")]
    [InlineData("0.10", "\"0.10\"")]
    public void Money_is_written_as_a_decimal_string(string amount, string expectedJson)
    {
        Assert.Equal(expectedJson, MedianJson(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Largest_amount_is_written_with_every_digit()
    {
        Assert.Equal("\"9999999999999999.99\"", MedianJson(Transaction.MaxAmount));
    }

    [Theory]
    [InlineData("\"9999999999999999.99\"")]
    [InlineData("9999999999999999.99")] // a number, as written before the change: exact in .NET
    public void Largest_amount_is_read_exactly_from_a_string_and_from_a_number(string literal)
    {
        Assert.Equal(Transaction.MaxAmount, Read(literal).MedianAmount);
    }

    [Theory]
    [InlineData("\"5.4E+3\"")]
    [InlineData("\"5,400.00\"")]
    [InlineData("\" 5400.00\"")]
    [InlineData("\"NaN\"")]
    [InlineData("\"\"")]
    [InlineData("true")]
    public void Anything_but_a_plain_decimal_is_rejected(string literal)
    {
        var error = Assert.Throws<JsonException>(() => Read(literal));
        Assert.Equal("$.medianAmount", error.Path);
    }
}
