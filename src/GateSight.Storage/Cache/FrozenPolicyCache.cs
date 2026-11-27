using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using GateSight.Application.Abstractions;
using GateSight.Domain.Policies;

namespace GateSight.Storage.Cache;

/// <summary>
/// Lock-free L1 policy cache backed by <see cref="FrozenDictionary{TKey,TValue}"/>.
/// Reads use <see cref="Volatile.Read{T}"/> with zero locking and zero allocations;
/// mutations build a fresh immutable snapshot off the hot path and swap atomically via <see cref="Interlocked.Exchange{T}"/>.
/// </summary>
public sealed class FrozenPolicyCache : IPolicyCache
{
    private static readonly FrozenDictionary<string, PlatePolicy> EmptySnapshot =
        new Dictionary<string, PlatePolicy>(0, StringComparer.Ordinal).ToFrozenDictionary(StringComparer.Ordinal);

    private FrozenDictionary<string, PlatePolicy> _snapshot;
    private readonly Lock _writeLock = new();
    private long _snapshotVersion;

    public FrozenPolicyCache()
        : this(Array.Empty<PlatePolicy>())
    {
    }

    public FrozenPolicyCache(IEnumerable<PlatePolicy> initialPolicies)
    {
        ArgumentNullException.ThrowIfNull(initialPolicies);
        _snapshot = BuildSnapshot(initialPolicies);
        _snapshotVersion = 1;
    }

    public int Count => Volatile.Read(ref _snapshot).Count;

    public long SnapshotVersion => Volatile.Read(ref _snapshotVersion);

    public bool TryGetPolicy(string normalizedPlate, [NotNullWhen(true)] out PlatePolicy? policy)
    {
        if (string.IsNullOrEmpty(normalizedPlate))
        {
            policy = null;
            return false;
        }

        var snapshot = Volatile.Read(ref _snapshot);
        return snapshot.TryGetValue(normalizedPlate, out policy);
    }

    public bool TryGetPolicy(ReadOnlySpan<char> normalizedPlate, [NotNullWhen(true)] out PlatePolicy? policy)
    {
        if (normalizedPlate.IsEmpty)
        {
            policy = null;
            return false;
        }

        var snapshot = Volatile.Read(ref _snapshot);
        var lookup = snapshot.GetAlternateLookup<ReadOnlySpan<char>>();
        return lookup.TryGetValue(normalizedPlate, out policy);
    }

    public IReadOnlyCollection<PlatePolicy> GetAll()
    {
        var snapshot = Volatile.Read(ref _snapshot);
        return snapshot.Values;
    }

    public void ReplaceAll(IEnumerable<PlatePolicy> policies)
    {
        ArgumentNullException.ThrowIfNull(policies);

        lock (_writeLock)
        {
            var nextSnapshot = BuildSnapshot(policies);
            Interlocked.Exchange(ref _snapshot, nextSnapshot);
            Interlocked.Increment(ref _snapshotVersion);
        }
    }

    public void Upsert(PlatePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(policy.Plate);

        var key = NormalizeKey(policy.Plate);
        var normalizedPolicy = string.Equals(policy.Plate, key, StringComparison.Ordinal)
            ? policy
            : policy with { Plate = key };

        lock (_writeLock)
        {
            var current = Volatile.Read(ref _snapshot);
            var builder = new Dictionary<string, PlatePolicy>(current.Count + 1, StringComparer.Ordinal);
            foreach (var entry in current)
            {
                builder[entry.Key] = entry.Value;
            }

            builder[key] = normalizedPolicy;
            var nextSnapshot = builder.ToFrozenDictionary(StringComparer.Ordinal);
            Interlocked.Exchange(ref _snapshot, nextSnapshot);
            Interlocked.Increment(ref _snapshotVersion);
        }
    }

    public bool Remove(string normalizedPlate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedPlate);
        var key = NormalizeKey(normalizedPlate);

        lock (_writeLock)
        {
            var current = Volatile.Read(ref _snapshot);
            if (!current.ContainsKey(key))
            {
                return false;
            }

            var builder = new Dictionary<string, PlatePolicy>(Math.Max(0, current.Count - 1), StringComparer.Ordinal);
            foreach (var entry in current)
            {
                if (!string.Equals(entry.Key, key, StringComparison.Ordinal))
                {
                    builder[entry.Key] = entry.Value;
                }
            }

            var nextSnapshot = builder.ToFrozenDictionary(StringComparer.Ordinal);
            Interlocked.Exchange(ref _snapshot, nextSnapshot);
            Interlocked.Increment(ref _snapshotVersion);
            return true;
        }
    }

    private static FrozenDictionary<string, PlatePolicy> BuildSnapshot(IEnumerable<PlatePolicy> policies)
    {
        var map = new Dictionary<string, PlatePolicy>(StringComparer.Ordinal);
        foreach (var policy in policies)
        {
            if (policy is null || string.IsNullOrWhiteSpace(policy.Plate))
            {
                continue;
            }

            var key = NormalizeKey(policy.Plate);
            map[key] = string.Equals(policy.Plate, key, StringComparison.Ordinal)
                ? policy
                : policy with { Plate = key };
        }

        return map.Count == 0
            ? EmptySnapshot
            : map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string NormalizeKey(string plate) => plate.Trim().ToUpperInvariant();
}
