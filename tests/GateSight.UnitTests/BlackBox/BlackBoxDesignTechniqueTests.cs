using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using GateSight.Inference.Postprocessing;
using GateSight.Storage.Cache;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GateSight.UnitTests.BlackBox;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class BlackBoxDesignTechniqueTests
{
    // --- Equivalence Partitioning (EP) ---

    [Theory]
    [InlineData("ABC1D23", true, PlateFormat.Mercosul)]
    [InlineData("XYZ9876", true, PlateFormat.Legacy)]
    [InlineData("AB1234", false, PlateFormat.Unknown)]
    [InlineData("ABC1D234", false, PlateFormat.Unknown)]
    [InlineData("3BC1D23", false, PlateFormat.Unknown)]
    [InlineData("ABC1DX3", false, PlateFormat.Unknown)]
    [InlineData("ÇBC1D23", false, PlateFormat.Unknown)]
    public void EquivalencePartitioning_BrazilianPlateClasses_ClassifyCorrectly(
        string rawInput,
        bool expectedValid,
        PlateFormat expectedFormat)
    {
        var result = MercosulPlateNormalizer.Normalize(rawInput.AsSpan(), 0.90);

        Assert.Equal(expectedValid, result.IsValid);
        Assert.Equal(expectedFormat, result.Format);
    }

    // --- Boundary Value Analysis (BVA) ---

    [Theory]
    [InlineData("ABC1D23", 0, true)]
    [InlineData("0BC1D23", 1, true)]
    [InlineData("08C1D23", 2, true)]
    [InlineData("08C1D2O", 3, false)]
    public void BoundaryValueAnalysis_NormalizerCorrectionLimit_EnforcesMaxTwoByDefault(
        string rawInput,
        int expectedCorrectionsIfValid,
        bool expectedValid)
    {
        var result = MercosulPlateNormalizer.Normalize(rawInput.AsSpan(), 0.95);

        Assert.Equal(expectedValid, result.IsValid);
        if (expectedValid)
        {
            Assert.Equal(expectedCorrectionsIfValid, result.CorrectionCount);
        }
    }

    [Theory]
    [InlineData(-0.01, 0.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(0.65, 0.65)]
    [InlineData(1.0, 1.0)]
    [InlineData(1.01, 1.0)]
    [InlineData(double.NaN, 0.0)]
    [InlineData(double.PositiveInfinity, 0.0)]
    public void BoundaryValueAnalysis_NormalizerConfidenceClamping_StaysWithinUnitInterval(
        double rawConfidence,
        double expectedAdjusted)
    {
        var result = MercosulPlateNormalizer.Normalize("ABC1D23".AsSpan(), rawConfidence);

        Assert.True(result.IsValid);
        Assert.Equal(expectedAdjusted, result.AdjustedConfidence, precision: 6);
    }

    [Theory]
    [InlineData(0.6499, ConsensusStatus.DroppedLowConfidence)]
    [InlineData(0.6500, ConsensusStatus.Pending)]
    public void BoundaryValueAnalysis_ConsensusMinFrameConfidence_RespectsThreshold(
        double confidence,
        ConsensusStatus expectedStatus)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);

        var result = aggregator.Observe("GATE-BVA", "ABC1D23", PlateFormat.Mercosul, confidence);

        Assert.Equal(expectedStatus, result.Status);
    }

    [Theory]
    [InlineData(449, ConsensusStatus.Reached)]
    [InlineData(450, ConsensusStatus.Reached)]
    [InlineData(451, ConsensusStatus.Pending)]
    public void BoundaryValueAnalysis_ConsensusWindowDuration_InclusiveAt450MsAndExpiredAt451Ms(
        int elapsedMsBeforeThirdFrame,
        ConsensusStatus expectedStatus)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var options = new ConsensusOptions { WindowDurationMs = 450, MinVotesRequired = 3, MinWeightedScore = 2.40 };
        var aggregator = new MultiFrameConsensusAggregator(options, time);

        aggregator.Observe("GATE-BVA", "ABC1D23", PlateFormat.Mercosul, 0.85);
        time.Advance(TimeSpan.FromMilliseconds(100));
        aggregator.Observe("GATE-BVA", "ABC1D23", PlateFormat.Mercosul, 0.85);

        time.Advance(TimeSpan.FromMilliseconds(elapsedMsBeforeThirdFrame - 100));
        var third = aggregator.Observe("GATE-BVA", "ABC1D23", PlateFormat.Mercosul, 0.85);

        Assert.Equal(expectedStatus, third.Status);
    }

    [Theory]
    [InlineData(0.9699, false)]
    [InlineData(0.9700, true)]
    public void BoundaryValueAnalysis_ConsensusFastTrackConfidence_TriggersAtExact097(
        double confidence,
        bool expectedFastTrack)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);

        aggregator.Observe("GATE-FT", "ABC1D23", PlateFormat.Mercosul, confidence);
        time.Advance(TimeSpan.FromMilliseconds(40));
        var second = aggregator.Observe("GATE-FT", "ABC1D23", PlateFormat.Mercosul, confidence);

        Assert.Equal(expectedFastTrack, second.IsReached && second.IsFastTrack);
    }

    [Theory]
    [InlineData(14999, true)]
    [InlineData(15000, false)]
    public void BoundaryValueAnalysis_AntiPassbackCooldown_ReleasesAtExact15Seconds(
        int elapsedMs,
        bool expectedInCooldown)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var guard = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(15) }, time);

        guard.Record("GATE-N1", "ABC1D23");
        time.Advance(TimeSpan.FromMilliseconds(elapsedMs));

        Assert.Equal(expectedInCooldown, guard.IsInCooldown("GATE-N1", "ABC1D23", out _));
    }

    [Theory]
    [InlineData(0.449f, 0)]
    [InlineData(0.450f, 1)]
    public void BoundaryValueAnalysis_NmsMinConfidence_IncludesExactThreshold(
        float confidence,
        int expectedKept)
    {
        Span<Detection> detections = [new Detection(new BoundingBox(0.1f, 0.1f, 0.4f, 0.2f), confidence, 0)];

        var kept = NonMaxSuppression.FilterInPlace(detections, iouThreshold: 0.45f, minConfidence: 0.45f);

        Assert.Equal(expectedKept, kept);
    }

    // --- Decision Table Testing ---

    [Theory]
    [InlineData(true, true, false, AccessRule.Authorized, GateMode.StrictWhitelistOnly, DecisionOutcome.DebounceIgnored, DecisionReason.AntiPassbackCooldown, false, false, false)]
    [InlineData(false, true, false, AccessRule.Blacklisted, GateMode.OpenVisitorAllowed, DecisionOutcome.DenyBlacklisted, DecisionReason.BlacklistedPolicy, false, true, true)]
    [InlineData(false, true, false, AccessRule.Blacklisted, GateMode.StrictWhitelistOnly, DecisionOutcome.DenyBlacklisted, DecisionReason.BlacklistedPolicy, false, true, true)]
    [InlineData(false, true, false, AccessRule.Authorized, GateMode.StrictWhitelistOnly, DecisionOutcome.Allow, DecisionReason.AuthorizedPolicy, true, true, true)]
    [InlineData(false, true, false, AccessRule.Vip, GateMode.StrictWhitelistOnly, DecisionOutcome.Allow, DecisionReason.VipPolicy, true, true, true)]
    [InlineData(false, true, true, AccessRule.Authorized, GateMode.StrictWhitelistOnly, DecisionOutcome.DenyUnknown, DecisionReason.PolicyExpired, false, true, true)]
    [InlineData(false, true, true, AccessRule.Authorized, GateMode.OpenVisitorAllowed, DecisionOutcome.Allow, DecisionReason.OpenVisitorMode, true, true, true)]
    [InlineData(false, false, false, AccessRule.Authorized, GateMode.StrictWhitelistOnly, DecisionOutcome.DenyUnknown, DecisionReason.UnknownPlateStrictMode, false, true, true)]
    [InlineData(false, false, false, AccessRule.Authorized, GateMode.OpenVisitorAllowed, DecisionOutcome.Allow, DecisionReason.OpenVisitorMode, true, true, true)]
    public void DecisionTable_GateDecisionEngine_CoversAllRuleCombinations(
        bool inCooldown,
        bool policyExists,
        bool policyExpired,
        AccessRule accessRule,
        GateMode gateMode,
        DecisionOutcome expectedOutcome,
        DecisionReason expectedReason,
        bool expectedOpen,
        bool expectedPersist,
        bool expectedOutbox)
    {
        var now = new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        var cache = new FrozenPolicyCache();

        if (policyExists)
        {
            var validUntil = policyExpired ? now.AddSeconds(-1) : now.AddHours(1);
            cache.Upsert(new PlatePolicy("ABC1D23", accessRule, VehicleType.EV, ValidUntilUtc: validUntil));
        }

        var guard = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(15) }, time);
        if (inCooldown)
        {
            guard.Record("GATE-DT", "ABC1D23");
        }

        var engine = new GateDecisionEngine(cache, guard, new GateDecisionOptions { Mode = gateMode }, time);
        var decision = engine.Evaluate("GATE-DT", "ABC1D23", PlateFormat.Mercosul, 0.94, 3);

        Assert.Equal(expectedOutcome, decision.Outcome);
        Assert.Equal(expectedReason, decision.Reason);
        Assert.Equal(expectedOpen, decision.ShouldOpenBarrier);
        Assert.Equal(expectedPersist, decision.ShouldPersistAudit);
        Assert.Equal(expectedOutbox, decision.ShouldEnqueueOutbox);
    }

    // --- State Transition Testing ---

    [Fact]
    public void StateTransition_GateLifecycle_TransitionsThroughDenyAllowDebounceAndReopen()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var cache = new FrozenPolicyCache([new PlatePolicy("STR1A23", AccessRule.Blacklisted)]);
        var guard = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(15) }, time);
        var engine = new GateDecisionEngine(cache, guard, new GateDecisionOptions { Mode = GateMode.StrictWhitelistOnly }, time);

        // State 1: Blacklisted -> Denied
        var s1 = engine.Evaluate("GATE-ST", "STR1A23", PlateFormat.Mercosul, 0.93, 3);
        Assert.Equal(BarrierState.Denied, s1.BarrierState);
        Assert.Equal(DecisionOutcome.DenyBlacklisted, s1.Outcome);

        // State 2: Policy updated to Authorized -> Open (no cooldown blocked it)
        cache.Upsert(new PlatePolicy("STR1A23", AccessRule.Authorized));
        var s2 = engine.Evaluate("GATE-ST", "STR1A23", PlateFormat.Mercosul, 0.94, 3);
        Assert.Equal(BarrierState.Open, s2.BarrierState);
        Assert.Equal(DecisionOutcome.Allow, s2.Outcome);

        // State 3: Duplicate read during cooldown -> DebounceIgnored
        time.Advance(TimeSpan.FromSeconds(4));
        var s3 = engine.Evaluate("GATE-ST", "STR1A23", PlateFormat.Mercosul, 0.95, 3);
        Assert.Equal(DecisionOutcome.DebounceIgnored, s3.Outcome);
        Assert.False(s3.ShouldOpenBarrier);

        // State 4: Policy revoked + cooldown expired -> Denied (Unknown)
        cache.Remove("STR1A23");
        time.Advance(TimeSpan.FromSeconds(12));
        var s4 = engine.Evaluate("GATE-ST", "STR1A23", PlateFormat.Mercosul, 0.95, 3);
        Assert.Equal(BarrierState.Denied, s4.BarrierState);
        Assert.Equal(DecisionOutcome.DenyUnknown, s4.Outcome);
    }
}
