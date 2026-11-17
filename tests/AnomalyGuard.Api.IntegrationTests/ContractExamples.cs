using AnomalyGuard.Api.Application.Analyses.Contracts;

namespace AnomalyGuard.Api.IntegrationTests;

/// <summary>The message described by tests/contracts/analysis-requested.v1.json, as a .NET object.</summary>
public static class ContractExamples
{
    public static AnalysisRequestedV1 AnalysisRequested() => new(
        Guid.Parse("11111111-1111-4111-8111-111111111111"),
        1,
        Guid.Parse("22222222-2222-4222-8222-222222222222"),
        Guid.Parse("33333333-3333-4333-8333-333333333333"),
        Guid.Parse("44444444-4444-4444-8444-444444444444"),
        Guid.Parse("55555555-5555-4555-8555-555555555555"),
        Guid.Parse("66666666-6666-4666-8666-666666666666"),
        new AnalysisRequestedV1.TransactionData(
            5400.00m, "PLN", "merchant-17", "electronics", new DateTimeOffset(2026, 11, 15, 10, 0, 0, TimeSpan.Zero)),
        new AnalysisRequestedV1.ContextData(
            1, 4, 12, 30, 1750.00m, 2.5, true, new DateTimeOffset(2026, 11, 15, 10, 0, 1, TimeSpan.Zero)),
        new AnalysisRequestedV1.ProfileData(
            Guid.Parse("77777777-7777-4777-8777-777777777777"), 3, 120.0000m, 150.0000m, 3.2),
        ProfileWasStale: false,
        FeatureSchemaVersion: 1,
        RequestedModelVersion: "rules-v0");
}
