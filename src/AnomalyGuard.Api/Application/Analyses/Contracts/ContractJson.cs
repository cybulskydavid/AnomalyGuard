using System.Text.Json;

namespace AnomalyGuard.Api.Application.Analyses.Contracts;

/// <summary>JSON settings for the Pub/Sub messages, used for both writing and reading them.</summary>
public static class ContractJson
{
    /// <summary>
    /// camelCase like the web defaults, but strict on input: a constructor parameter missing from the JSON,
    /// or a null where the contract has no nullable type, fails instead of silently becoming a default
    /// value (false, 0, Guid.Empty). Without this, a result missing "isAnomaly" would be stored as
    /// "not an anomaly".
    /// </summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };
}
