using GateSight.Domain.Consensus;
using GateSight.Domain.Plates;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GateSight.UnitTests.Consensus;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class MultiFrameConsensusAggregatorTests
{
    [Fact]
    public void Observe_BurstWithBlurryFirstFrame_ReachesConsensusOnTruePlate()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);

        // Frame #1 (t=0ms): blurry misread ABC1D28
        var r1 = aggregator.Observe("GATE-N1", "ABC1D28", PlateFormat.Mercosul, 0.71);
        Assert.Equal(ConsensusStatus.Pending, r1.Status);

        // Frame #2 (t=60ms): ABC1D23
        time.Advance(TimeSpan.FromMilliseconds(60));
        var r2 = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.91);
        Assert.Equal(ConsensusStatus.Pending, r2.Status);

        // Frame #3 (t=120ms): corrected A8C1D23 -> ABC1D23
        time.Advance(TimeSpan.FromMilliseconds(60));
        var r3 = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.86);
        Assert.Equal(ConsensusStatus.Pending, r3.Status);

        // Frame #4 (t=180ms): ABC1D23 reaches 3 votes and weighted score 2.71
        time.Advance(TimeSpan.FromMilliseconds(60));
        var r4 = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.94);

        Assert.Equal(ConsensusStatus.Reached, r4.Status);
        Assert.False(r4.IsFastTrack);
        Assert.Equal("ABC1D23", r4.WinningPlate);
        Assert.Equal(PlateFormat.Mercosul, r4.PlateFormat);
        Assert.Equal(3, r4.VotesCount);
        Assert.Equal(2.71, r4.WeightedScore, precision: 6);
        Assert.Equal(2.71 / 3.0, r4.ConsolidatedConfidence, precision: 6);

        // Active window is cleared after consensus
        Assert.Empty(aggregator.GetActiveCandidates("GATE-N1"));
    }

    [Fact]
    public void Observe_TwoConsecutiveHighConfidenceFrames_TriggersFastTrack()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);

        var r1 = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.98);
        Assert.Equal(ConsensusStatus.Pending, r1.Status);

        time.Advance(TimeSpan.FromMilliseconds(50));
        var r2 = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.97);

        Assert.Equal(ConsensusStatus.Reached, r2.Status);
        Assert.True(r2.IsFastTrack);
        Assert.Equal("ABC1D23", r2.WinningPlate);
        Assert.Equal(2, r2.VotesCount);
        Assert.Equal(1.95, r2.WeightedScore, precision: 6);
    }

    [Fact]
    public void Observe_TwoNonConsecutiveHighConfidenceFrames_DoesNotFastTrack()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);

        var r1 = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.99);
        Assert.Equal(ConsensusStatus.Pending, r1.Status);

        time.Advance(TimeSpan.FromMilliseconds(40));
        var r2 = aggregator.Observe("GATE-N1", "ABC1D28", PlateFormat.Mercosul, 0.72);
        Assert.Equal(ConsensusStatus.Pending, r2.Status);

        time.Advance(TimeSpan.FromMilliseconds(40));
        var r3 = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.99);
        Assert.Equal(ConsensusStatus.Pending, r3.Status); // Not consecutive, only 2 votes
    }

    [Fact]
    public void Observe_FramesOutsideSlidingWindow_ExpireAndDoNotCountTowardQuorum()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var options = new ConsensusOptions { WindowDurationMs = 450, MinVotesRequired = 3, MinWeightedScore = 2.40 };
        var aggregator = new MultiFrameConsensusAggregator(options, time);

        _ = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.90);
        time.Advance(TimeSpan.FromMilliseconds(100));
        _ = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.90);

        // Advance past window duration for first frame (now t=500ms, cutoff=50ms -> frame at t=0ms expired)
        time.Advance(TimeSpan.FromMilliseconds(400));
        var result = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.90);

        Assert.Equal(ConsensusStatus.Pending, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(2, candidate.Votes);
        Assert.Equal(1.80, candidate.WeightedScore, precision: 6);
    }

    [Fact]
    public void Observe_CompetingCandidateWithHigherWeightedScore_PreventsPrematureQuorumUntilTieBreaker()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var options = new ConsensusOptions
        {
            WindowDurationMs = 1000,
            MinVotesRequired = 3,
            MinFrameConfidence = 0.60,
            MinWeightedScore = 1.85,
            FastTrackMinVotes = 0
        };
        var aggregator = new MultiFrameConsensusAggregator(options, time);

        // Plate A: 2 high-confidence votes => weighted score 1.92 (does not meet MinVotesRequired=3 yet)
        Assert.Equal(ConsensusStatus.Pending, aggregator.Observe("GATE-T2", "AAA1A11", PlateFormat.Mercosul, 0.96).Status);
        time.Advance(TimeSpan.FromMilliseconds(20));
        Assert.Equal(ConsensusStatus.Pending, aggregator.Observe("GATE-T2", "AAA1A11", PlateFormat.Mercosul, 0.96).Status);

        // Plate B: 3 low-confidence votes => weighted score 1.89 (meets MinVotes=3 & MinWeightedScore=1.85,
        // but Plate A still leads with 1.92 > 1.89)
        time.Advance(TimeSpan.FromMilliseconds(20));
        aggregator.Observe("GATE-T2", "BBB2B22", PlateFormat.Mercosul, 0.63);
        time.Advance(TimeSpan.FromMilliseconds(20));
        aggregator.Observe("GATE-T2", "BBB2B22", PlateFormat.Mercosul, 0.63);
        time.Advance(TimeSpan.FromMilliseconds(20));
        var b3 = aggregator.Observe("GATE-T2", "BBB2B22", PlateFormat.Mercosul, 0.63);

        Assert.Equal(ConsensusStatus.Pending, b3.Status);
        Assert.Equal(2, b3.Candidates.Count);
        Assert.Equal("AAA1A11", b3.Candidates[0].Plate);

        // Next frame for Plate A breaks the deadlock cleanly -> A wins
        time.Advance(TimeSpan.FromMilliseconds(20));
        var a3 = aggregator.Observe("GATE-T2", "AAA1A11", PlateFormat.Mercosul, 0.90);
        Assert.Equal(ConsensusStatus.Reached, a3.Status);
        Assert.Equal("AAA1A11", a3.WinningPlate);
        Assert.Equal(3, a3.VotesCount);
        Assert.Equal(2.82, a3.WeightedScore, precision: 6);
    }

    [Fact]
    public void Observe_LowConfidenceAndInvalidFrames_AreDroppedWithoutContaminatingWindow()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);

        var invalid = aggregator.Observe("GATE-N1", null, PlateFormat.Unknown, 0.95, isValid: false);
        Assert.Equal(ConsensusStatus.DroppedInvalid, invalid.Status);

        var lowConf = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.64);
        Assert.Equal(ConsensusStatus.DroppedLowConfidence, lowConf.Status);

        Assert.Empty(aggregator.GetActiveCandidates("GATE-N1"));
    }

    [Fact]
    public void Observe_RequiresBothMinVotesAndMinWeightedScore()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);

        // 3 votes * 0.70 = 2.10 < 2.40 -> still Pending
        Assert.Equal(ConsensusStatus.Pending, aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.70).Status);
        Assert.Equal(ConsensusStatus.Pending, aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.70).Status);
        var third = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.70);
        Assert.Equal(ConsensusStatus.Pending, third.Status);

        // 4th vote * 0.70 = 2.80 >= 2.40 -> Reached
        var fourth = aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.70);
        Assert.Equal(ConsensusStatus.Reached, fourth.Status);
        Assert.Equal(4, fourth.VotesCount);
        Assert.Equal(2.80, fourth.WeightedScore, precision: 6);
    }

    [Fact]
    public void Observe_DifferentGates_MaintainIsolatedWindows()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);

        aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.90);
        aggregator.Observe("GATE-N1", "ABC1D23", PlateFormat.Mercosul, 0.90);
        var s1 = aggregator.Observe("GATE-S2", "ABC1D23", PlateFormat.Mercosul, 0.90);

        Assert.Equal(ConsensusStatus.Pending, s1.Status);
        Assert.Equal(1, Assert.Single(aggregator.GetActiveCandidates("GATE-S2")).Votes);
        Assert.Equal(2, Assert.Single(aggregator.GetActiveCandidates("GATE-N1")).Votes);
    }
}
