namespace GateSight.Domain.Policies;

public sealed record PlatePolicy(
    string Plate,
    AccessRule AccessRule,
    VehicleType VehicleType = VehicleType.Standard,
    string? OwnerLabel = null,
    DateTimeOffset? ValidUntilUtc = null,
    int Version = 1,
    DateTimeOffset UpdatedAtUtc = default)
{
    public bool IsExpiredAt(DateTimeOffset utcNow) =>
        ValidUntilUtc.HasValue && ValidUntilUtc.Value < utcNow;
}
