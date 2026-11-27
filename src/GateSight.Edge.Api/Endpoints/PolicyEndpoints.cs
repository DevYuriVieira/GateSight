using GateSight.Application.Abstractions;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;

namespace GateSight.Edge.Api.Endpoints;

public sealed record UpsertPolicyRequest(
    string AccessRule,
    string? VehicleType = "Standard",
    string? OwnerLabel = null,
    DateTimeOffset? ValidUntilUtc = null);

public static class PolicyEndpoints
{
    public static IEndpointRouteBuilder MapPolicyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/policies").WithTags("Policies");

        group.MapGet("/", (IPolicyCache policyCache) =>
        {
            var items = policyCache.GetAll()
                .OrderBy(p => p.Plate, StringComparer.Ordinal)
                .Select(p => new
                {
                    plate = p.Plate,
                    accessRule = p.AccessRule.ToString(),
                    vehicleType = p.VehicleType.ToString(),
                    ownerLabel = p.OwnerLabel,
                    validUntilUtc = p.ValidUntilUtc,
                    version = p.Version,
                    updatedAtUtc = p.UpdatedAtUtc
                });

            return Results.Ok(new
            {
                snapshotVersion = policyCache.SnapshotVersion,
                count = policyCache.Count,
                items
            });
        });

        group.MapPut("/{plate}", async (
            string plate,
            UpsertPolicyRequest request,
            IEdgeStorage storage,
            IPolicyCache policyCache,
            TimeProvider timeProvider,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var normalized = MercosulPlateNormalizer.Normalize(plate.AsSpan(), rawConfidence: 1.0, maxCorrections: 0);
            if (!normalized.IsValid || normalized.NormalizedPlate is null)
            {
                return Results.Problem(
                    title: "Invalid Plate Format",
                    detail: $"Plate '{plate}' does not match Brazilian Mercosul (LLLNLNN) or Legacy (LLLNNNN) format.",
                    statusCode: StatusCodes.Status400BadRequest,
                    type: "https://gatesight.edge/errors/invalid-plate",
                    extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
            }

            if (!Enum.TryParse<AccessRule>(request.AccessRule, ignoreCase: true, out var accessRule))
            {
                return Results.Problem(
                    title: "Invalid Access Rule",
                    detail: $"AccessRule '{request.AccessRule}' must be Authorized, Vip, or Blacklisted.",
                    statusCode: StatusCodes.Status400BadRequest,
                    type: "https://gatesight.edge/errors/invalid-access-rule",
                    extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
            }

            var vehicleType = VehicleType.Standard;
            if (!string.IsNullOrWhiteSpace(request.VehicleType) &&
                !Enum.TryParse(request.VehicleType, ignoreCase: true, out vehicleType))
            {
                return Results.Problem(
                    title: "Invalid Vehicle Type",
                    detail: $"VehicleType '{request.VehicleType}' must be Standard, EV, SUV, PCD, or Moto.",
                    statusCode: StatusCodes.Status400BadRequest,
                    type: "https://gatesight.edge/errors/invalid-vehicle-type",
                    extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
            }

            var existingVersion = policyCache.TryGetPolicy(normalized.NormalizedPlate, out var existing)
                ? existing.Version + 1
                : 1;

            var policy = new PlatePolicy(
                Plate: normalized.NormalizedPlate,
                AccessRule: accessRule,
                VehicleType: vehicleType,
                OwnerLabel: request.OwnerLabel,
                ValidUntilUtc: request.ValidUntilUtc,
                Version: existingVersion,
                UpdatedAtUtc: timeProvider.GetUtcNow());

            await storage.UpsertPolicyAsync(policy, cancellationToken).ConfigureAwait(false);
            policyCache.Upsert(policy);

            return Results.Ok(new
            {
                plate = policy.Plate,
                accessRule = policy.AccessRule.ToString(),
                vehicleType = policy.VehicleType.ToString(),
                ownerLabel = policy.OwnerLabel,
                validUntilUtc = policy.ValidUntilUtc,
                version = policy.Version,
                snapshotVersion = policyCache.SnapshotVersion
            });
        }).AddEndpointFilter<ApiKeyEndpointFilter>();

        group.MapDelete("/{plate}", async (
            string plate,
            IEdgeStorage storage,
            IPolicyCache policyCache,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var key = plate.Trim().ToUpperInvariant().Replace("-", string.Empty);
            var deleted = await storage.DeletePolicyAsync(key, cancellationToken).ConfigureAwait(false);
            var removedCache = policyCache.Remove(key);

            if (!deleted && !removedCache)
            {
                return Results.Problem(
                    title: "Policy Not Found",
                    detail: $"No policy found for plate '{key}'.",
                    statusCode: StatusCodes.Status404NotFound,
                    type: "https://gatesight.edge/errors/policy-not-found",
                    extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
            }

            return Results.NoContent();
        }).AddEndpointFilter<ApiKeyEndpointFilter>();

        return app;
    }
}
