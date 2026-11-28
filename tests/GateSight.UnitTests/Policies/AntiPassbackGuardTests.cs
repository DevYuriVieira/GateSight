using GateSight.Domain.Policies;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GateSight.UnitTests.Policies;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class AntiPassbackGuardTests
{
    [Fact]
    public void IsInCooldown_BlocksSameGateAndPlateUntilCooldownExpires()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var guard = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(15) }, time);

        Assert.False(guard.IsInCooldown("GATE-N1", "ABC1D23", out _));

        guard.Record("GATE-N1", "ABC1D23");

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.True(guard.IsInCooldown("GATE-N1", "ABC1D23", out var remaining));
        Assert.Equal(TimeSpan.FromSeconds(10), remaining);

        // Different gate is NOT blocked
        Assert.False(guard.IsInCooldown("GATE-S2", "ABC1D23", out _));

        // Different plate on same gate is NOT blocked
        Assert.False(guard.IsInCooldown("GATE-N1", "XYZ9K88", out _));

        // Advance to exact expiration (15s total)
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.False(guard.IsInCooldown("GATE-N1", "ABC1D23", out var afterExpiry));
        Assert.Equal(TimeSpan.Zero, afterExpiry);
    }

    [Fact]
    public void TryAcquire_EnforcesAtomicCooldown()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var guard = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(15) }, time);

        Assert.True(guard.TryAcquire("GATE-N1", "ABC1D23", out var r1));
        Assert.Equal(TimeSpan.Zero, r1);

        time.Advance(TimeSpan.FromSeconds(3));
        Assert.False(guard.TryAcquire("GATE-N1", "ABC1D23", out var r2));
        Assert.Equal(TimeSpan.FromSeconds(12), r2);
    }

    [Fact]
    public void PurgeExpired_RemovesOnlyExpiredEntries()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var guard = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(15) }, time);

        guard.Record("GATE-N1", "AAA1A11");
        time.Advance(TimeSpan.FromSeconds(10));
        guard.Record("GATE-N1", "BBB2B22");

        // At t=16s: AAA1A11 expired (at 15s), BBB2B22 still active (expires at 25s)
        time.Advance(TimeSpan.FromSeconds(6));
        var purged = guard.PurgeExpired();

        Assert.Equal(1, purged);
        Assert.Equal(1, guard.TrackedCount);
        Assert.False(guard.IsInCooldown("GATE-N1", "AAA1A11", out _));
        Assert.True(guard.IsInCooldown("GATE-N1", "BBB2B22", out _));
    }

    [Fact]
    public void ZeroCooldown_NeverBlocks()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var guard = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.Zero }, time);

        guard.Record("GATE-N1", "ABC1D23");
        Assert.False(guard.IsInCooldown("GATE-N1", "ABC1D23", out _));
        Assert.True(guard.TryAcquire("GATE-N1", "ABC1D23", out _));
    }
}
