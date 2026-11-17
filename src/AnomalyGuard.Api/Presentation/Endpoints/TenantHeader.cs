using Microsoft.OpenApi;

namespace AnomalyGuard.Api.Presentation.Endpoints;

/// <summary>
/// LOCAL DEMO SIMPLIFICATION, NOT production-secure: the tenant is taken from a plain header that any
/// caller can set. A real deployment must derive it from a validated token instead.
/// </summary>
public static class TenantHeader
{
    public const string Name = "X-Tenant-Id";

    /// <summary>Reads a non-empty tenant id from the request header; false when it is missing or malformed.</summary>
    public static bool TryGetTenantId(this HttpContext httpContext, out Guid tenantId)
    {
        tenantId = Guid.Empty;

        return httpContext.Request.Headers.TryGetValue(Name, out var values)
            && Guid.TryParse(values.ToString(), out tenantId)
            && tenantId != Guid.Empty;
    }

    /// <summary>
    /// Declares the header on every operation of the group, so the OpenAPI document lists it and the
    /// API reference UI offers a field for it. Documentation only; the endpoints still read it themselves.
    /// </summary>
    public static RouteGroupBuilder RequireTenantHeaderInOpenApi(this RouteGroupBuilder group) =>
        group.AddOpenApiOperationTransformer((operation, _, _) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = Name,
                In = ParameterLocation.Header,
                Required = true,
                Description = "Id of the calling tenant. Local demo simplification, not production-secure.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" }
            });

            return Task.CompletedTask;
        });
}
