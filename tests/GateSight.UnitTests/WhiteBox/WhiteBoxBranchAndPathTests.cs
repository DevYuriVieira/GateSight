using System.Buffers;
using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using GateSight.Domain.Consensus;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using GateSight.Inference.Postprocessing;
using GateSight.Inference.Preprocessing;
using GateSight.Storage.Cache;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GateSight.UnitTests.WhiteBox;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "WhiteBox")]
public sealed class WhiteBoxBranchAndPathTests
{
    [Fact]
    public void MercosulPlateNormalizer_InternalGuardsAndBufferChecks_HandleEdgePaths()
    {
        Assert.Throws<ArgumentException>(() =>
        {
            Span<char> small = stackalloc char[6];
            MercosulPlateNormalizer.TryNormalize("ABC1D23".AsSpan(), small, 0.9, out _, out _, out _);
        });

        Span<char> buffer = stackalloc char[7];
        Assert.False(MercosulPlateNormalizer.TryNormalize("ABC1D23".AsSpan(), buffer, 0.9, out _, out _, out _, maxCorrections: -1));
        Assert.Equal(string.Empty, default(LicensePlate).ToString());
    }

    [Fact]
    public void ConsensusOptions_Validate_RejectsAllInvalidOptionBranches()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsensusOptions { WindowDurationMs = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsensusOptions { MinVotesRequired = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsensusOptions { MinFrameConfidence = -0.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsensusOptions { MinFrameConfidence = 1.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsensusOptions { MinWeightedScore = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsensusOptions { FastTrackConfidence = -0.1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsensusOptions { FastTrackConfidence = 1.2 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ConsensusOptions { FastTrackMinVotes = -1 }.Validate());
    }

    [Fact]
    public void MultiFrameConsensusAggregator_OutOfOrderStaleFrameAndResetPaths_BehaveSafely()
    {
        var baseTime = new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(baseTime);
        var aggregator = new MultiFrameConsensusAggregator(new ConsensusOptions { WindowDurationMs = 450 }, time);

        Assert.Empty(aggregator.GetActiveCandidates("UNKNOWN-GATE"));

        aggregator.Observe(new FrameObservation("GATE-WB", "ABC1D23", PlateFormat.Mercosul, 0.90, default, baseTime.AddMilliseconds(600)));

        // Out-of-order frame older than cutoff (600ms - 450ms = 150ms) is ignored without corrupting window
        var staleResult = aggregator.Observe(new FrameObservation("GATE-WB", "ABC1D23", PlateFormat.Mercosul, 0.95, default, baseTime));
        Assert.Equal(ConsensusStatus.Pending, staleResult.Status);
        Assert.Equal(1, Assert.Single(staleResult.Candidates).Votes);

        aggregator.ResetGate("GATE-WB");
        Assert.Empty(aggregator.GetActiveCandidates("GATE-WB"));
    }

    [Fact]
    public void AntiPassbackGuard_AutoPurgeThresholdAndResetPaths_PreventUnboundedGrowth()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(-1) }));

        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var guard = new AntiPassbackGuard(new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(5) }, time);

        Assert.Equal(0, guard.PurgeExpired());

        for (var i = 0; i < 63; i++)
        {
            guard.Record("GATE-AP", $"AAA{i / 10:D1}A{i % 10:D2}");
        }

        Assert.Equal(63, guard.TrackedCount);

        // Advance past expiration and trigger the 64th write (AutoPurgeWriteThreshold)
        time.Advance(TimeSpan.FromSeconds(10));
        guard.Record("GATE-AP", "ZZZ9Z99");

        Assert.Equal(1, guard.TrackedCount);
        guard.Reset();
        Assert.Equal(0, guard.TrackedCount);
    }

    [Fact]
    public void FrozenPolicyCache_EmptyNullAndNormalizationBranches_HandleCleanly()
    {
        var cache = new FrozenPolicyCache([
            new PlatePolicy("  ", AccessRule.Authorized),
            new PlatePolicy(" abc1d23 ", AccessRule.Vip)
        ]);

        Assert.Equal(1, cache.Count);
        Assert.False(cache.TryGetPolicy(string.Empty, out _));
        Assert.False(cache.TryGetPolicy(ReadOnlySpan<char>.Empty, out _));
        Assert.True(cache.TryGetPolicy("ABC1D23", out var p));
        Assert.Equal(AccessRule.Vip, p.AccessRule);
        Assert.True(cache.Remove(" abc1d23 "));
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void RgbToTensorPreprocessor_ValidationAndEdgeRoiBranches_ThrowAndClampCorrectly()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RgbToTensorPreprocessor.RentAndConvert(new byte[12], 0, 2, 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => RgbToTensorPreprocessor.RentAndConvert(new byte[12], 2, 2, 0, 2));
        Assert.Throws<ArgumentException>(() => RgbToTensorPreprocessor.RentAndConvert(new byte[3], 2, 2, 2, 2));

        Assert.Throws<ArgumentException>(() =>
        {
            Span<float> tooSmall = stackalloc float[4];
            RgbToTensorPreprocessor.ConvertInto(new byte[12], 2, 2, tooSmall, 2, 2);
        });

        // Edge ROI extending past 1.0 clamps safely without IndexOutOfRangeException
        var rgb = new byte[4 * 4 * 3];
        Array.Fill(rgb, (byte)255);
        using var edgeRoi = RgbToTensorPreprocessor.RentAndConvert(rgb, 4, 4, 2, 2, new BoundingBox(0.95f, 0.95f, 0.5f, 0.5f));
        Assert.All(edgeRoi.Span.ToArray(), v => Assert.Equal(1.0f, v, precision: 4));
    }

    [Fact]
    public void NonMaxSuppression_EmptySingleDegenerateAndIouEdgeBranches_WorkCorrectly()
    {
        Assert.Equal(0, NonMaxSuppression.FilterInPlace(Span<Detection>.Empty));

        Span<Detection> degenerate =
        [
            new Detection(new BoundingBox(0.1f, 0.1f, 0f, 0.2f), 0.99f, 0),
            new Detection(new BoundingBox(0.1f, 0.1f, 0.2f, 0f), 0.99f, 0)
        ];
        Assert.Equal(0, NonMaxSuppression.FilterInPlace(degenerate));

        var boxA = new BoundingBox(0.0f, 0.0f, 0.2f, 0.2f);
        var boxDisjoint = new BoundingBox(0.5f, 0.5f, 0.2f, 0.2f);
        Assert.Equal(0.0f, NonMaxSuppression.ComputeIoU(boxA, boxDisjoint));
        Assert.Equal(1.0f, NonMaxSuppression.ComputeIoU(boxA, boxA), precision: 5);
    }

    [Fact]
    public void CtcGreedyDecoder_NonZeroBlankIndexHeapFallbackAndInvalidArgs_WorkCorrectly()
    {
        Assert.Equal(string.Empty, CtcGreedyDecoder.Decode([], 0, 4, "ABC".AsSpan()).Text);
        Assert.Throws<ArgumentException>(() => CtcGreedyDecoder.Decode(new float[2], 2, 4, "ABC".AsSpan()));

        // Blank index at end (class 3) and timeSteps > 256 exercises heap fallback buffer
        const int timeSteps = 260;
        const int numClasses = 4;
        var logits = new float[timeSteps * numClasses];
        for (var t = 0; t < timeSteps; t++)
        {
            var cls = t switch
            {
                0 => 0, // A
                1 => 1, // B
                2 => 2, // C
                _ => 3  // blank
            };
            for (var c = 0; c < numClasses; c++)
            {
                logits[(t * numClasses) + c] = c == cls ? 8f : -1f;
            }
        }

        var decoded = CtcGreedyDecoder.Decode(logits, timeSteps, numClasses, "ABC".AsSpan(), blankIndex: 3);
        Assert.Equal("ABC", decoded.Text);
        Assert.True(decoded.AverageConfidence > 0.99);
    }

    [Fact]
    public void SyncRetryPolicyAndFrameChannel_GuardBranches_ValidateAndReleasePooledBuffers()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SyncRetryPolicy(baseDelay: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SyncRetryPolicy(baseDelay: TimeSpan.FromSeconds(10), maxDelay: TimeSpan.FromSeconds(5)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FrameIngestionChannel(capacity: 0));

        var policy = new SyncRetryPolicy(nextDouble: () => 0.5);
        Assert.Equal(TimeSpan.FromSeconds(30), policy.ComputeDelay(100));

        var channel = new FrameIngestionChannel(capacity: 1);
        var rented = ArrayPool<byte>.Shared.Rent(12);
        channel.TryEnqueue(new FrameEnvelope("G1", rented, 2, 2, DateTimeOffset.UtcNow, FrameIndex: 1, IsPooledBuffer: true));
        channel.TryEnqueue(new FrameEnvelope("G1", [], 1, 1, DateTimeOffset.UtcNow, FrameIndex: 2));
        Assert.Equal(1, channel.DroppedBackpressureCount);

        channel.Complete();
        Assert.False(channel.TryEnqueue(new FrameEnvelope("G1", [], 1, 1, DateTimeOffset.UtcNow)));
    }
}
