using System.Text.Json;

namespace AnomalyGuard.Api.Infrastructure.Serialization;

/// <summary>JSON settings for inter-service contracts, shared by incoming and outgoing adapters.</summary>
public static class ContractJson
{
    /// <summary>
    /// camelCase like the web defaults, but strict on input: a constructor parameter missing from the JSON,
    /// or a null where the contract has no nullable type, fails instead of silently becoming a default
    /// value (false, 0, Guid.Empty). Without this, a result missing "isAnomaly" would be stored as
    /// "not an anomaly".
    /// <para>
    /// Every decimal in the contracts is a money amount and is written as a decimal string, see
    /// <see cref="MoneyJsonConverter.Contract"/>. A non-money value that must be exact would need its own type.
    /// </para>
    /// </summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { MoneyJsonConverter.Contract }
    };
}
