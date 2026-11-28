using GateSight.Domain.Policies;
using GateSight.Storage.Cache;
using Xunit;

namespace GateSight.UnitTests.Storage;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "WhiteBox")]
public sealed class FrozenPolicyCacheTests
{
    [Fact]
    public void EmptyCache_SupportsStringAndSpanLookupWithoutThrowing()
    {
        var cache = new FrozenPolicyCache();

        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGetPolicy("ABC1D23", out var p1));
        Assert.Null(p1);
        Assert.False(cache.TryGetPolicy("ABC1D23".AsSpan(), out var p2));
        Assert.Null(p2);
    }

    [Fact]
    public void UpsertReplaceRemove_AtomicallyUpdatesSnapshotAndVersion()
    {
        var cache = new FrozenPolicyCache();
        var initialVersion = cache.SnapshotVersion;

        cache.Upsert(new PlatePolicy(" abc1d23 ", AccessRule.Authorized, VehicleType.EV, "Mensalista #104"));

        Assert.Equal(1, cache.Count);
        Assert.Equal(initialVersion + 1, cache.SnapshotVersion);
        Assert.True(cache.TryGetPolicy("ABC1D23", out var found));
        Assert.Equal(AccessRule.Authorized, found.AccessRule);
        Assert.Equal(VehicleType.EV, found.VehicleType);

        // Span lookup hits the same entry
        Assert.True(cache.TryGetPolicy("ABC1D23".AsSpan(), out var foundSpan));
        Assert.Equal(found, foundSpan);

        // ReplaceAll swaps the entire dictionary
        cache.ReplaceAll([
            new PlatePolicy("XYZ9K88", AccessRule.Vip, VehicleType.SUV),
            new PlatePolicy("BAD0X99", AccessRule.Blacklisted, VehicleType.Standard)
        ]);

        Assert.Equal(2, cache.Count);
        Assert.False(cache.TryGetPolicy("ABC1D23", out _));
        Assert.True(cache.TryGetPolicy("XYZ9K88", out var vip));
        Assert.Equal(AccessRule.Vip, vip.AccessRule);

        // Remove returns true when present and false when absent
        Assert.True(cache.Remove("XYZ9K88"));
        Assert.False(cache.Remove("XYZ9K88"));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void TryGetPolicy_SpanLookup_AllocatesZeroBytes()
    {
        var cache = new FrozenPolicyCache([
            new PlatePolicy("ABC1D23", AccessRule.Authorized, VehicleType.EV),
            new PlatePolicy("XYZ9K88", AccessRule.Blacklisted, VehicleType.Standard)
        ]);

        ReadOnlySpan<char> plate = "ABC1D23".AsSpan();
        _ = cache.TryGetPolicy(plate, out _);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var hit = cache.TryGetPolicy(plate, out var policy);
        var after = GC.GetAllocatedBytesForCurrentThread();

        Assert.True(hit);
        Assert.NotNull(policy);
        Assert.Equal(0, after - before);
    }

    [Fact]
    public async Task ConcurrentReadsAndAtomicSwaps_RemainLockFreeConsistentAndExceptionFree()
    {
        var initial = Enumerable.Range(0, 200)
            .Select(i => new PlatePolicy($"AAA{i:D1}A{i % 100:D2}", AccessRule.Authorized, VehicleType.Standard, Version: 1))
            .ToArray();

        var cache = new FrozenPolicyCache(initial);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

        var readerTasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            var reads = 0L;
            while (!cts.IsCancellationRequested)
            {
                if (cache.TryGetPolicy("AAA1A01", out var p1))
                {
                    Assert.True(p1.AccessRule is AccessRule.Authorized or AccessRule.Vip);
                }

                if (cache.TryGetPolicy("AAA1A01".AsSpan(), out var p2))
                {
                    Assert.Equal("AAA1A01", p2.Plate);
                }

                reads++;
            }

            return reads;
        })).ToArray();

        var writerTask = Task.Run(() =>
        {
            var swaps = 0;
            while (!cts.IsCancellationRequested)
            {
                var rule = swaps % 2 == 0 ? AccessRule.Vip : AccessRule.Authorized;
                cache.ReplaceAll([
                    new PlatePolicy("AAA1A01", rule, VehicleType.EV, Version: swaps + 2),
                    new PlatePolicy("BBB2B02", AccessRule.Blacklisted, VehicleType.Standard, Version: swaps + 2)
                ]);
                swaps++;
            }

            return swaps;
        });

        var totalReads = (await Task.WhenAll(readerTasks)).Sum();
        var totalSwaps = await writerTask;

        Assert.True(totalReads > 1_000, $"Expected > 1000 concurrent reads, observed {totalReads}.");
        Assert.True(totalSwaps > 5, $"Expected > 5 atomic swaps, observed {totalSwaps}.");
        Assert.True(cache.SnapshotVersion > 1);
    }
}
