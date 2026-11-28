using System.Diagnostics.CodeAnalysis;

namespace GateSight.Domain.Policies;

public interface IPolicyLookup
{
    bool TryGetPolicy(string normalizedPlate, [NotNullWhen(true)] out PlatePolicy? policy);

    bool TryGetPolicy(ReadOnlySpan<char> normalizedPlate, [NotNullWhen(true)] out PlatePolicy? policy);
}
