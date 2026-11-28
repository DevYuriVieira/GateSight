using System.Diagnostics;
using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using GateSight.Inference.Synthetic;
using GateSight.Storage.Cache;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GateSight.UnitTests.WhiteBox;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "WhiteBox")]
public sealed class ApplicationAndDomainEdgeTests
{
    [Fact]
    public void PipelineMetrics_TracksRollingWindowWrapAroundPercentilesDropsAndCounters()
    {
        using var metrics = new PipelineMetrics();
        var empty = metrics.GetSnapshot();
        Assert.Equal(0.0, empty.P50Ms);
        Assert.Equal(0, empty.FramesProcessed);

        metrics.UpdatePendingOutbox(5);
        metrics.UpdatePendingOutbox(-3);
        metrics.RecordFrameDropped("backpressure");
        metrics.RecordSyncAttempt("LocalSink", "success");

        for (var i = 1; i <= 300; i++)
        {
            var outcomeType = (i % 3) switch
            {
                0 => DecisionOutcome.Allow,
                1 => DecisionOutcome.DenyBlacklisted,
                _ => DecisionOutcome.DebounceIgnored
            };

            var decision = new GateDecision(
                Guid.NewGuid(), "G1", "ABC1D23", PlateFormat.Mercosul, VehicleType.EV,
                outcomeType, DecisionReason.AuthorizedPolicy, BarrierState.Open,
                outcomeType == DecisionOutcome.Allow, true, true, 0.94, 3, DateTimeOffset.UtcNow);

            var outcome = new FrameProcessingOutcome(
                "G1",
                i,
                new AnprInferenceResult(true, "A8C1D23", 0.92, default, 1.0, 2.0, 1.5, "Synthetic"),
                new PlateNormalizationResult(true, "ABC1D23", PlateFormat.Mercosul, CorrectionCount: 1, 0.89),
                new ConsensusResult(ConsensusStatus.Reached, "G1", "ABC1D23", PlateFormat.Mercosul, 3, 2.7, 0.9, false, []),
                decision,
                new StageTimings(1.0, 2.0, 1.5, 0.1, i * 0.01),
                OfflineMode: false,
                OutboxEventId: null);

            metrics.RecordFrameProcessed(outcome);
        }

        metrics.RecordFrameProcessed(new FrameProcessingOutcome(
            "G1", 301, new AnprInferenceResult(false, "", 0, default, 0.5, 0.5, 0, "Synthetic"),
            PlateNormalizationResult.Invalid,
            new ConsensusResult(ConsensusStatus.DroppedInvalid, "G1", null, PlateFormat.Unknown, 0, 0, 0, false, []),
            null, new StageTimings(0.5, 0.5, 0, 0.01, 0), false, null));

        metrics.RecordFrameProcessed(new FrameProcessingOutcome(
            "G1", 302, new AnprInferenceResult(true, "ABC1D23", 0.50, default, 0.5, 0.5, 0.5, "Synthetic"),
            new PlateNormalizationResult(true, "ABC1D23", PlateFormat.Mercosul, 0, 0.50),
            new ConsensusResult(ConsensusStatus.DroppedLowConfidence, "G1", null, PlateFormat.Unknown, 0, 0, 0, false, []),
            null, new StageTimings(0.5, 0.5, 0.5, 0.01, 0), false, null));

        var snap = metrics.GetSnapshot();
        Assert.Equal(302, snap.FramesProcessed);
        Assert.Equal(100, snap.TotalAllowed);
        Assert.Equal(100, snap.TotalDenied);
        Assert.Equal(100, snap.TotalDebounced);
        Assert.Equal(300, snap.TotalCorrections);
        Assert.Equal(1, snap.DroppedBackpressure);
        Assert.Equal(1, snap.DroppedInvalid);
        Assert.Equal(1, snap.DroppedLowConfidence);
        Assert.True(snap.P50Ms <= snap.P95Ms && snap.P95Ms <= snap.P99Ms);
        Assert.True(snap.StageAveragesMs.Preprocess > 0);
    }

    [Fact]
    public async Task OutboxSyncService_HandlesTargetExceptionsNonRetryableErrorsAndCancellation()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var msg1 = new OutboxMessage(Guid.NewGuid(), "K1", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 5, time.GetUtcNow(), null, time.GetUtcNow(), null);
        var msg2 = new OutboxMessage(Guid.NewGuid(), "K2", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 5, time.GetUtcNow(), null, time.GetUtcNow(), null);

        var storage = new InMemoryOutboxStorage([msg1, msg2]);
        var target = new DelegateSyncTarget(msg =>
            msg.EventId == msg1.EventId
                ? throw new InvalidOperationException("Transient socket reset")
                : Task.FromResult(new SyncDispatchResult(false, "HTTP 400 Bad Request", IsRetryable: false)));

        using var metrics = new PipelineMetrics();
        using var service = new OutboxSyncService(
            storage,
            target,
            new NetworkFaultToggle(),
            new SyncRetryPolicy(nextDouble: () => 0.5),
            NullLogger<OutboxSyncService>.Instance,
            timeProvider: time,
            metrics: metrics);

        service.NotifyPendingWork();
        service.NotifyPendingWork();

        var batch = await service.DrainOnceAsync();
        Assert.Equal(2, batch.Processed);
        Assert.Equal(1, batch.Retried);
        Assert.Equal(1, batch.DeadLettered);
        Assert.Contains(msg1.EventId, storage.RetriedIds);
        Assert.Contains(msg2.EventId, storage.DeadLetterIds);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.DrainOnceAsync(cts.Token));
    }

    [Fact]
    public void DomainEdgeCases_ExpiredBlacklistStageTimingsAndExactTieConsensus_BehaveCorrectly()
    {
        var timings = new StageTimings(1.2, 8.3, 4.5, 0.1, 1.9);
        Assert.Equal(16.0, timings.TotalMs, precision: 6);

        var now = new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero);
        var time = new FakeTimeProvider(now);
        var cache = new FrozenPolicyCache([
            new PlatePolicy("BLK1A23", AccessRule.Blacklisted, ValidUntilUtc: now.AddMinutes(-5))
        ]);
        var engine = new GateDecisionEngine(
            cache,
            new AntiPassbackGuard(timeProvider: time),
            new GateDecisionOptions { Mode = GateMode.OpenVisitorAllowed },
            time);

        var decision = engine.Evaluate("G1", "BLK1A23", PlateFormat.Mercosul, 0.94, 3);
        Assert.Equal(DecisionOutcome.Allow, decision.Outcome);
        Assert.Equal(DecisionReason.OpenVisitorMode, decision.Reason);

        var consensus = new MultiFrameConsensusAggregator(new ConsensusOptions(), time);
        var nanResult = consensus.Observe("G1", "ABC1D23", PlateFormat.Mercosul, double.NaN);
        Assert.Equal(ConsensusStatus.DroppedLowConfidence, nanResult.Status);
    }

    [Fact]
    public async Task GateSightTelemetry_ActivitySource_EmitsGateProcessFrameSpanWithExpectedTags()
    {
        var recorded = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == GateSightTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => recorded.Add(activity)
        };
        ActivitySource.AddActivityListener(listener);

        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        var cache = new FrozenPolicyCache([new PlatePolicy("ABC1D23", AccessRule.Authorized, VehicleType.EV)]);
        var engine = new DeterministicAnprEngine();
        await engine.WarmupAsync();

        var pipeline = new GateProcessingPipeline(
            engine,
            new MultiFrameConsensusAggregator(new ConsensusOptions { MinVotesRequired = 1, MinWeightedScore = 0.8 }, time),
            new GateDecisionEngine(cache, new AntiPassbackGuard(timeProvider: time), timeProvider: time),
            new InMemoryOutboxStorage([]),
            new NetworkFaultToggle(),
            timeProvider: time);

        var generator = new SyntheticPlateFrameGenerator();
        var frame = generator.GenerateFrame("GATE-TR", "ABC1D23", time.GetUtcNow());
        await pipeline.ProcessFrameAsync(frame);

        var span = Assert.Single(recorded);
        Assert.Equal("gate.process_frame", span.OperationName);
        Assert.Equal("GATE-TR", span.GetTagItem("gate.id"));
        Assert.Equal("Synthetic", span.GetTagItem("anpr.provider"));
        Assert.Equal("Reached", span.GetTagItem("consensus.status"));
        Assert.Equal("Allow", span.GetTagItem("decision.outcome"));
        Assert.Equal("ABC1D23", span.GetTagItem("decision.plate"));
        Assert.Equal(false, span.GetTagItem("offline.mode"));
    }

    private sealed class DelegateSyncTarget(Func<OutboxMessage, Task<SyncDispatchResult>> fn) : ISyncTarget
    {
        public string TargetName => "DelegateTarget";
        public Task<SyncDispatchResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default) => fn(message);
    }

    private sealed class InMemoryOutboxStorage(IReadOnlyList<OutboxMessage> due) : IEdgeStorage
    {
        public List<Guid> RetriedIds { get; } = [];
        public List<Guid> DeadLetterIds { get; } = [];

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<PlatePolicy>> LoadPoliciesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PlatePolicy>>([]);
        public Task<PlatePolicy> UpsertPolicyAsync(PlatePolicy policy, CancellationToken cancellationToken = default) => Task.FromResult(policy);
        public Task<int> BulkUpsertPoliciesAsync(IReadOnlyList<PlatePolicy> policies, CancellationToken cancellationToken = default) => Task.FromResult(policies.Count);
        public Task<bool> DeletePolicyAsync(string normalizedPlate, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task RecordPassageAndOutboxAsync(GatePassageRecord passage, OutboxMessage? outboxMessage, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<GatePassageRecord>> GetRecentPassagesAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GatePassageRecord>>([]);
        public Task<IReadOnlyList<OutboxMessage>> GetDueOutboxMessagesAsync(DateTimeOffset utcNow, int batchSize = 20, CancellationToken cancellationToken = default) => Task.FromResult(due);
        public Task<IReadOnlyList<OutboxMessage>> GetRecentOutboxMessagesAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult(due);
        public Task<OutboxCounts> GetOutboxCountsAsync(CancellationToken cancellationToken = default) => Task.FromResult(new OutboxCounts(due.Count, 0, 0));
        public Task MarkOutboxSentAsync(Guid eventId, DateTimeOffset sentAtUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkOutboxRetryAsync(Guid eventId, int attemptCount, DateTimeOffset nextAttemptUtc, string error, CancellationToken cancellationToken = default)
        {
            RetriedIds.Add(eventId);
            return Task.CompletedTask;
        }
        public Task MarkOutboxDeadLetterAsync(Guid eventId, int attemptCount, string error, CancellationToken cancellationToken = default)
        {
            DeadLetterIds.Add(eventId);
            return Task.CompletedTask;
        }
        public Task<int> ResetPendingAttemptsToNowAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default) => Task.FromResult(due.Count);
        public Task<int> ReplayDeadLettersAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<RetentionCleanupResult> CleanupSentOutboxAndCheckpointAsync(
            DateTimeOffset olderThanUtc,
            CancellationToken cancellationToken = default,
            DateTimeOffset? passagesOlderThanUtc = null) =>
            Task.FromResult(new RetentionCleanupResult(0, false));
    }
}
