using System.Diagnostics.CodeAnalysis;

namespace GateSight.Domain.Policies;

/// <summary>
/// Read-only L1 lookup abstraction used by <see cref="Decisions.GateDecisionEngine"/> on the lock-free hot path.
/// </summary>
public interface IPolicyLookup
{
    bool TryGetPolicy(string normalizedPlate, [NotNullWhen(true)] out PlatePolicy? policy);

    bool TryGetPolicy(ReadOnlySpan<char> normalizedPlate, [NotNullWhen(true)] out PlatePolicy? policy);
}
