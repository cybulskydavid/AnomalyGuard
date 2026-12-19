using System.Buffers;
using System.Text;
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
    [InlineData("\"123456789012345678901234.5678\"", "123456789012345678901234.5678")] // 28 digits: still exact
    [InlineData("0.05", "0.05")]
    [InlineData("-0.10", "-0.10")]
    public void Amount_that_fits_a_decimal_is_read_exactly(string literal, string expected)
    {
        var amount = Read(literal).MedianAmount;

        Assert.Equal(expected, amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("\"9999999999999999.990000000000001\"")] // 31 digits: decimal.Parse would round it to ...99.99
    [InlineData("9999999999999999.990000000000001")]   // the same as a JSON number
    [InlineData("\"0.00000000000000000000000000001\"")]  // more than 28 decimal places: would become 0
    [InlineData("12345678901234567890123456789")]     // 29 digits: not every 29-digit value fits, so none is read
    public void Amount_a_decimal_cannot_hold_exactly_is_rejected_instead_of_rounded(string literal)
    {
        var error = Assert.ThrowsAny<JsonException>(() => Read(literal));
        Assert.Equal("$.medianAmount", error.Path);
    }

    [Theory]
    [InlineData("9999999999999999.99", true)]
    [InlineData("9999999999999999.990000000000001", false)]
    public void Number_split_across_buffer_segments_is_checked_like_any_other(string number, bool accepted)
    {
        // Request bodies can arrive in several buffers; a token that spans them has no single ValueSpan.
        var json = Encoding.UTF8.GetBytes($$"""{"medianAmount": {{number}}, "averageDailyTransactions": 3.2}""");
        var split = Array.IndexOf(json, (byte)'.'); // inside the number
        var first = new Segment(json.AsMemory(0, split));
        var last = first.Append(json.AsMemory(split));

        var read = () =>
        {
            var reader = new Utf8JsonReader(new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length));
            return JsonSerializer.Deserialize<PreviewAnalysisRequest.ProfileData>(ref reader, ContractJson.Options)!;
        };

        if (accepted)
            Assert.Equal(Transaction.MaxAmount, read().MedianAmount);
        else
            Assert.ThrowsAny<JsonException>(read);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }

    [Theory]
    [InlineData("\"5.4E+3\"")]
    [InlineData("5.4E+3")] // a number follows the same rule
    [InlineData("\"5,400.00\"")]
    [InlineData("\" 5400.00\"")]
    [InlineData("\"NaN\"")]
    [InlineData("\"\"")]
    [InlineData("true")]
    public void Anything_but_a_plain_decimal_is_rejected(string literal)
    {
        var error = Assert.ThrowsAny<JsonException>(() => Read(literal));
        Assert.Equal("$.medianAmount", error.Path);
    }
}
