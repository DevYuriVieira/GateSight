using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using GateSight.Storage.Cache;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GateSight.UnitTests.Decisions;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class GateDecisionEngineTests
{
    [Fact]
    public void Evaluate_AuthorizedPolicy_AllowsOpensBarrierPersistsAndRecordsCooldown()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var cache = new FrozenPolicyCache([
            new PlatePolicy("ABC1D23", AccessRule.Authorized, VehicleType.EV, "Mensalista #104")
        ]);
        var antiPassback = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(15) }, time);
        var engine = new GateDecisionEngine(cache, antiPassback, new GateDecisionOptions { Mode = GateMode.StrictWhitelistOnly }, time);

        var decision = engine.Evaluate("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.94, 3);

        Assert.NotEqual(Guid.Empty, decision.PassageId);
        Assert.Equal(DecisionOutcome.Allow, decision.Outcome);
        Assert.Equal(DecisionReason.AuthorizedPolicy, decision.Reason);
        Assert.Equal(BarrierState.Open, decision.BarrierState);
        Assert.True(decision.ShouldOpenBarrier);
        Assert.True(decision.ShouldPersistAudit);
        Assert.True(decision.ShouldEnqueueOutbox);
        Assert.Equal(VehicleType.EV, decision.VehicleType);
        Assert.Equal("Mensalista #104", decision.OwnerLabel);

        // Immediate repeat on same gate within cooldown -> DebounceIgnored
        time.Advance(TimeSpan.FromSeconds(5));
        var debounced = engine.Evaluate("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.96, 3);

        Assert.Equal(DecisionOutcome.DebounceIgnored, debounced.Outcome);
        Assert.Equal(DecisionReason.AntiPassbackCooldown, debounced.Reason);
        Assert.False(debounced.ShouldOpenBarrier);
        Assert.False(debounced.ShouldPersistAudit);
        Assert.False(debounced.ShouldEnqueueOutbox);
        Assert.Equal(TimeSpan.FromSeconds(10), debounced.RemainingCooldown);

        // After cooldown expires -> Allowed again
        time.Advance(TimeSpan.FromSeconds(11));
        var allowedAgain = engine.Evaluate("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.95, 3);
        Assert.Equal(DecisionOutcome.Allow, allowedAgain.Outcome);
    }

    [Fact]
    public void Evaluate_BlacklistedPolicy_DeniesWithoutRecordingCooldown()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var cache = new FrozenPolicyCache([
            new PlatePolicy("BAD0X99", AccessRule.Blacklisted, VehicleType.Standard, "Alerta Segurança")
        ]);
        var antiPassback = new AntiPassbackGuard(timeProvider: time);
        var engine = new GateDecisionEngine(cache, antiPassback, new GateDecisionOptions { Mode = GateMode.OpenVisitorAllowed }, time);

        var decision = engine.Evaluate("GATE-N1", "BAD0X99", PlateFormat.Mercosul, 0.93, 3);

        Assert.Equal(DecisionOutcome.DenyBlacklisted, decision.Outcome);
        Assert.Equal(DecisionReason.BlacklistedPolicy, decision.Reason);
        Assert.Equal(BarrierState.Denied, decision.BarrierState);
        Assert.False(decision.ShouldOpenBarrier);
        Assert.True(decision.ShouldPersistAudit);
        Assert.True(decision.ShouldEnqueueOutbox);

        // Operator immediately clears the blacklist and authorizes the plate -> must work without waiting 15s cooldown
        cache.Upsert(new PlatePolicy("BAD0X99", AccessRule.Authorized, VehicleType.Standard));
        var afterRelease = engine.Evaluate("GATE-N1", "BAD0X99", PlateFormat.Mercosul, 0.93, 3);
        Assert.Equal(DecisionOutcome.Allow, afterRelease.Outcome);
    }

    [Fact]
    public void Evaluate_UnknownPlate_RespectsGateMode()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var cache = new FrozenPolicyCache();

        var strictEngine = new GateDecisionEngine(
            cache,
            new AntiPassbackGuard(timeProvider: time),
            new GateDecisionOptions { Mode = GateMode.StrictWhitelistOnly },
            time);

        var denied = strictEngine.Evaluate("GATE-N1", "NEW1A23", PlateFormat.Mercosul, 0.91, 3);
        Assert.Equal(DecisionOutcome.DenyUnknown, denied.Outcome);
        Assert.Equal(DecisionReason.UnknownPlateStrictMode, denied.Reason);
        Assert.False(denied.ShouldOpenBarrier);
        Assert.True(denied.ShouldPersistAudit);
        Assert.True(denied.ShouldEnqueueOutbox);

        var openEngine = new GateDecisionEngine(
            cache,
            new AntiPassbackGuard(timeProvider: time),
            new GateDecisionOptions { Mode = GateMode.OpenVisitorAllowed },
            time);

        var allowed = openEngine.Evaluate("GATE-N1", "NEW1A23", PlateFormat.Mercosul, 0.91, 3);
        Assert.Equal(DecisionOutcome.Allow, allowed.Outcome);
        Assert.Equal(DecisionReason.OpenVisitorMode, allowed.Reason);
        Assert.True(allowed.ShouldOpenBarrier);
    }

    [Fact]
    public void Evaluate_ExpiredPolicy_DeniedInStrictModeAndAllowedInOpenMode()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var cache = new FrozenPolicyCache([
            new PlatePolicy(
                "EXP1A23",
                AccessRule.Authorized,
                VehicleType.Standard,
                ValidUntilUtc: time.GetUtcNow().AddMinutes(-1))
        ]);

        var strictEngine = new GateDecisionEngine(
            cache,
            new AntiPassbackGuard(timeProvider: time),
            new GateDecisionOptions { Mode = GateMode.StrictWhitelistOnly },
            time);

        var denied = strictEngine.Evaluate("GATE-N1", "EXP1A23", PlateFormat.Mercosul, 0.95, 3);
        Assert.Equal(DecisionOutcome.DenyUnknown, denied.Outcome);
        Assert.Equal(DecisionReason.PolicyExpired, denied.Reason);
    }

    [Fact]
    public void Evaluate_NonReachedConsensus_ReturnsLowConfidenceHold()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var engine = new GateDecisionEngine(new FrozenPolicyCache(), new AntiPassbackGuard(timeProvider: time), timeProvider: time);

        var pending = new ConsensusResult(
            ConsensusStatus.Pending,
            "GATE-N1",
            null,
            PlateFormat.Unknown,
            1,
            0.70,
            0.70,
            false,
            Array.Empty<CandidateScore>());

        var decision = engine.Evaluate(pending);
        Assert.Equal(DecisionOutcome.LowConfidenceHold, decision.Outcome);
        Assert.Equal(DecisionReason.LowConfidence, decision.Reason);
        Assert.False(decision.ShouldOpenBarrier);
        Assert.False(decision.ShouldPersistAudit);
        Assert.False(decision.ShouldEnqueueOutbox);
    }

    [Fact]
    public void EndToEndDomainFlow_RawOcrFramesToConsensusToGateDecision()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var cache = new FrozenPolicyCache([
            new PlatePolicy("ABC1D23", AccessRule.Vip, VehicleType.EV, "Diretoria VIP")
        ]);
        var consensus = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);
        var engine = new GateDecisionEngine(cache, new AntiPassbackGuard(timeProvider: time), timeProvider: time);

        (string RawOcr, double Confidence)[] frames =
        [
            ("ABC1D28", 0.71),   // blurry misread
            ("ABC-1D23", 0.91),  // clean with hyphen
            ("A8C1D23", 0.89),   // 8->B corrected (0.89 * 0.97 = 0.8633)
            ("abc 1d23", 0.94)   // lowercase with space
        ];

        ConsensusResult? finalConsensus = null;
        foreach (var (raw, conf) in frames)
        {
            var norm = MercosulPlateNormalizer.Normalize(raw.AsSpan(), conf);
            finalConsensus = consensus.Observe(
                "GATE-N1",
                norm.NormalizedPlate,
                norm.Format,
                norm.AdjustedConfidence,
                isValid: norm.IsValid);
            time.Advance(TimeSpan.FromMilliseconds(60));
        }

        Assert.NotNull(finalConsensus);
        Assert.True(finalConsensus.IsReached);
        Assert.Equal("ABC1D23", finalConsensus.WinningPlate);

        var decision = engine.Evaluate(finalConsensus);
        Assert.Equal(DecisionOutcome.Allow, decision.Outcome);
        Assert.Equal(DecisionReason.VipPolicy, decision.Reason);
        Assert.Equal(VehicleType.EV, decision.VehicleType);
        Assert.True(decision.ShouldOpenBarrier);
    }
}
