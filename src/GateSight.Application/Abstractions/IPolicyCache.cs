using GateSight.Domain.Policies;

namespace GateSight.Application.Abstractions;

/// <summary>
/// L1 in-memory policy cache supporting lock-free lookups and atomic snapshot replacement.
/// </summary>
public interface IPolicyCache : IPolicyLookup
{
    int Count { get; }
    long SnapshotVersion { get; }

    IReadOnlyCollection<PlatePolicy> GetAll();
    void ReplaceAll(IEnumerable<PlatePolicy> policies);
    void Upsert(PlatePolicy policy);
    bool Remove(string normalizedPlate);
}
