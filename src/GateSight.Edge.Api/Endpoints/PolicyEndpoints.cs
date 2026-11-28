using GateSight.Application.Abstractions;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;

namespace GateSight.Edge.Api.Endpoints;

public sealed record UpsertPolicyRequest(
    string AccessRule,
    string? VehicleType = "Standard",
    string? OwnerLabel = null,
    DateTimeOffset? ValidUntilUtc = null);

public sealed record BulkPolicyItem(
    string Plate,
    string AccessRule,
    string? VehicleType = "Standard",
    string? OwnerLabel = null,
    DateTimeOffset? ValidUntilUtc = null);

public sealed record BulkUpsertPoliciesRequest(IReadOnlyList<BulkPolicyItem> Items);

public sealed class PolicySyncGate : IDisposable
{
    private readonly SemaphoreSlim _mutex = new(1, 1);

    public Task WaitAsync(CancellationToken cancellationToken) => _mutex.WaitAsync(cancellationToken);
    public void Release() => _mutex.Release();
    public void Dispose() => _mutex.Dispose();
}

public static class PolicyEndpoints
{
    private const int MaxBulkBatchSize = 5000;
    private const int MaxOwnerLabelLength = 128;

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
        }).AddEndpointFilter<ReadApiKeyEndpointFilter>();

        group.MapPost("/bulk", async (
            BulkUpsertPoliciesRequest request,
            IEdgeStorage storage,
            IPolicyCache policyCache,
            PolicySyncGate syncGate,
            TimeProvider timeProvider,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            if (request.Items is null || request.Items.Count == 0 || request.Items.Count > MaxBulkBatchSize)
            {
                return Results.Problem(
                    title: "Invalid Bulk Policy Batch",
                    detail: $"Items must contain between 1 and {MaxBulkBatchSize} policies.",
                    statusCode: StatusCodes.Status400BadRequest,
                    type: "https://gatesight.edge/errors/invalid-bulk-batch",
                    extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
            }

            var now = timeProvider.GetUtcNow();
            var validated = new List<PlatePolicy>(request.Items.Count);

            for (var i = 0; i < request.Items.Count; i++)
            {
                var item = request.Items[i];
                var normalized = MercosulPlateNormalizer.Normalize(item.Plate.AsSpan(), rawConfidence: 1.0, maxCorrections: 0);
                if (!normalized.IsValid || normalized.NormalizedPlate is null)
                {
                    return Results.Problem(
                        title: "Invalid Plate Format",
                        detail: $"Item[{i}] plate '{item.Plate}' does not match Brazilian Mercosul (LLLNLNN) or Legacy (LLLNNNN) format.",
                        statusCode: StatusCodes.Status400BadRequest,
                        type: "https://gatesight.edge/errors/invalid-plate",
                        extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
                }

                if (!Enum.TryParse<AccessRule>(item.AccessRule, ignoreCase: true, out var accessRule))
                {
                    return Results.Problem(
                        title: "Invalid Access Rule",
                        detail: $"Item[{i}] AccessRule '{item.AccessRule}' must be Authorized, Vip, or Blacklisted.",
                        statusCode: StatusCodes.Status400BadRequest,
                        type: "https://gatesight.edge/errors/invalid-access-rule",
                        extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
                }

                var vehicleType = VehicleType.Standard;
                if (!string.IsNullOrWhiteSpace(item.VehicleType) &&
                    !Enum.TryParse(item.VehicleType, ignoreCase: true, out vehicleType))
                {
                    return Results.Problem(
                        title: "Invalid Vehicle Type",
                        detail: $"Item[{i}] VehicleType '{item.VehicleType}' must be Standard, EV, SUV, PCD, or Moto.",
                        statusCode: StatusCodes.Status400BadRequest,
                        type: "https://gatesight.edge/errors/invalid-vehicle-type",
                        extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
                }

                if (item.OwnerLabel is { Length: > MaxOwnerLabelLength })
                {
                    return Results.Problem(
                        title: "Invalid Owner Label",
                        detail: $"Item[{i}] OwnerLabel cannot exceed {MaxOwnerLabelLength} characters.",
                        statusCode: StatusCodes.Status400BadRequest,
                        type: "https://gatesight.edge/errors/invalid-owner-label",
                        extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
                }

                var existingVersion = policyCache.TryGetPolicy(normalized.NormalizedPlate, out var existing)
                    ? existing.Version + 1
                    : 1;

                validated.Add(new PlatePolicy(
                    Plate: normalized.NormalizedPlate,
                    AccessRule: accessRule,
                    VehicleType: vehicleType,
                    OwnerLabel: item.OwnerLabel,
                    ValidUntilUtc: item.ValidUntilUtc,
                    Version: existingVersion,
                    UpdatedAtUtc: now));
            }

            int upsertedCount;
            await syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                upsertedCount = await storage.BulkUpsertPoliciesAsync(validated, cancellationToken).ConfigureAwait(false);
                var allPolicies = await storage.LoadPoliciesAsync(cancellationToken).ConfigureAwait(false);
                policyCache.ReplaceAll(allPolicies);
            }
            finally
            {
                syncGate.Release();
            }

            return Results.Ok(new
            {
                upsertedCount,
                totalPolicies = policyCache.Count,
                snapshotVersion = policyCache.SnapshotVersion
            });
        }).AddEndpointFilter<ApiKeyEndpointFilter>();

        group.MapPut("/{plate}", async (
            string plate,
            UpsertPolicyRequest request,
            IEdgeStorage storage,
            IPolicyCache policyCache,
            PolicySyncGate syncGate,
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

            if (request.OwnerLabel is { Length: > MaxOwnerLabelLength })
            {
                return Results.Problem(
                    title: "Invalid Owner Label",
                    detail: $"OwnerLabel cannot exceed {MaxOwnerLabelLength} characters.",
                    statusCode: StatusCodes.Status400BadRequest,
                    type: "https://gatesight.edge/errors/invalid-owner-label",
                    extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
            }

            var policy = new PlatePolicy(
                Plate: normalized.NormalizedPlate,
                AccessRule: accessRule,
                VehicleType: vehicleType,
                OwnerLabel: request.OwnerLabel,
                ValidUntilUtc: request.ValidUntilUtc,
                Version: 1,
                UpdatedAtUtc: timeProvider.GetUtcNow());

            PlatePolicy persisted;
            await syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                persisted = await storage.UpsertPolicyAsync(policy, cancellationToken).ConfigureAwait(false);
                policyCache.Upsert(persisted);
            }
            finally
            {
                syncGate.Release();
            }

            return Results.Ok(new
            {
                plate = persisted.Plate,
                accessRule = persisted.AccessRule.ToString(),
                vehicleType = persisted.VehicleType.ToString(),
                ownerLabel = persisted.OwnerLabel,
                validUntilUtc = persisted.ValidUntilUtc,
                version = persisted.Version,
                snapshotVersion = policyCache.SnapshotVersion
            });
        }).AddEndpointFilter<ApiKeyEndpointFilter>();

        group.MapDelete("/{plate}", async (
            string plate,
            IEdgeStorage storage,
            IPolicyCache policyCache,
            PolicySyncGate syncGate,
            HttpContext httpContext,
            CancellationToken cancellationToken) =>
        {
            var normalized = MercosulPlateNormalizer.Normalize(plate.AsSpan(), rawConfidence: 1.0, maxCorrections: 0);
            var key = normalized.IsValid && normalized.NormalizedPlate is not null
                ? normalized.NormalizedPlate
                : plate.Trim().ToUpperInvariant().Replace("-", string.Empty);

            bool deleted;
            bool removedCache;
            await syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                deleted = await storage.DeletePolicyAsync(key, cancellationToken).ConfigureAwait(false);
                removedCache = policyCache.Remove(key);
            }
            finally
            {
                syncGate.Release();
            }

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
