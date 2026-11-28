using System.Collections.Concurrent;
using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Policies;
using GateSight.Inference.Synthetic;
using GateSight.Storage.Cache;
using GateSight.Storage.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GateSight.IntegrationTests;

[Trait("TestLevel", "Integration")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "WhiteBox")]
public sealed class EdgePipelineAndOfflineSyncTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public EdgePipelineAndOfflineSyncTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-it-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "gatesight-edge.db");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task FullPipeline_ValidBurstWithBlurAndOcrConfusion_CommitsWalAndDrainsOutboxToSent()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        using var store = CreateStore();
        await store.InitializeAsync();

        var journalMode = await store.GetJournalModeAsync();
        Assert.Equal("wal", journalMode, ignoreCase: true);

        var policy = new PlatePolicy("ABC1D23", AccessRule.Authorized, VehicleType.EV, "Mensalista #104", UpdatedAtUtc: time.GetUtcNow());
        await store.UpsertPolicyAsync(policy);
        var cache = new FrozenPolicyCache(await store.LoadPoliciesAsync());

        var target = new RecordingSyncTarget();
        var networkToggle = new NetworkFaultToggle();
        using var syncService = new OutboxSyncService(
            store,
            target,
            networkToggle,
            new SyncRetryPolicy(nextDouble: () => 0.5),
            NullLogger<OutboxSyncService>.Instance,
            timeProvider: time);

        var barrier = new RecordingBarrierActuator();
        var engine = new DeterministicAnprEngine();
        await engine.WarmupAsync();

        var pipeline = new GateProcessingPipeline(
            engine,
            new MultiFrameConsensusAggregator(new ConsensusOptions(), time),
            new GateDecisionEngine(cache, new AntiPassbackGuard(timeProvider: time), timeProvider: time),
            store,
            networkToggle,
            barrier,
            syncService,
            time);

        var generator = new SyntheticPlateFrameGenerator();
        var burst = generator.GenerateVehicleBurst(
            "GATE-N1",
            "ABC1D23",
            time.GetUtcNow(),
            frameCount: 4,
            blurryFrames: 1,
            injectOcrConfusion: true);

        FrameProcessingOutcome? finalOutcome = null;
        foreach (var frame in burst)
        {
            finalOutcome = await pipeline.ProcessFrameAsync(frame);
            time.Advance(TimeSpan.FromMilliseconds(60));
        }

        Assert.NotNull(finalOutcome);
        Assert.NotNull(finalOutcome.Decision);
        Assert.Equal(DecisionOutcome.Allow, finalOutcome.Decision.Outcome);
        Assert.Equal("ABC1D23", finalOutcome.Decision.Plate);
        Assert.False(finalOutcome.OfflineMode);
        Assert.True(finalOutcome.StageTimings.TotalMs >= 0.0);
        Assert.Single(barrier.Actuations);

        var passages = await store.GetRecentPassagesAsync();
        var persisted = Assert.Single(passages);
        Assert.Equal("ABC1D23", persisted.Plate);
        Assert.Equal(DecisionOutcome.Allow, persisted.Decision);
        Assert.False(persisted.OfflineMode);

        var countsBeforeDrain = await store.GetOutboxCountsAsync();
        Assert.Equal(new OutboxCounts(Pending: 1, Sent: 0, DeadLetter: 0), countsBeforeDrain);

        var drain = await syncService.DrainOnceAsync();
        Assert.Equal(1, drain.Sent);
        Assert.Single(target.DeliveredMessages);
        Assert.Equal("VehicleAdmitted", target.DeliveredMessages[0].EventType);

        var countsAfterDrain = await store.GetOutboxCountsAsync();
        Assert.Equal(new OutboxCounts(Pending: 0, Sent: 1, DeadLetter: 0), countsAfterDrain);
    }

    [Fact]
    public async Task NetworkOutageAndStoreRestart_ContinuesAdmittingAndDrainsAllEventsWithoutDuplicates()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 10, 0, TimeSpan.Zero));
        var networkToggle = new NetworkFaultToggle();
        networkToggle.SetOffline(true);

        var target = new RecordingSyncTarget();
        var generator = new SyntheticPlateFrameGenerator();

        // Phase A: Operate completely offline, persist 2 vehicles in SQLite WAL, then simulate process restart.
        using (var storeBeforeRestart = CreateStore())
        {
            await storeBeforeRestart.InitializeAsync();
            await storeBeforeRestart.UpsertPolicyAsync(new PlatePolicy("ABC1D23", AccessRule.Authorized, VehicleType.EV, UpdatedAtUtc: time.GetUtcNow()));
            await storeBeforeRestart.UpsertPolicyAsync(new PlatePolicy("XYZ9K88", AccessRule.Vip, VehicleType.SUV, UpdatedAtUtc: time.GetUtcNow()));

            var cache = new FrozenPolicyCache(await storeBeforeRestart.LoadPoliciesAsync());
            using var syncBeforeRestart = new OutboxSyncService(
                storeBeforeRestart,
                target,
                networkToggle,
                new SyncRetryPolicy(nextDouble: () => 0.5),
                NullLogger<OutboxSyncService>.Instance,
                timeProvider: time);

            var engine = new DeterministicAnprEngine();
            await engine.WarmupAsync();

            var pipeline = new GateProcessingPipeline(
                engine,
                new MultiFrameConsensusAggregator(new ConsensusOptions(), time),
                new GateDecisionEngine(cache, new AntiPassbackGuard(timeProvider: time), timeProvider: time),
                storeBeforeRestart,
                networkToggle,
                outboxSyncService: syncBeforeRestart,
                timeProvider: time);

            foreach (var plate in new[] { "ABC1D23", "XYZ9K88" })
            {
                var burst = generator.GenerateVehicleBurst("GATE-N1", plate, time.GetUtcNow(), frameCount: 3);
                FrameProcessingOutcome? last = null;
                foreach (var frame in burst)
                {
                    last = await pipeline.ProcessFrameAsync(frame);
                    time.Advance(TimeSpan.FromMilliseconds(50));
                }

                Assert.NotNull(last?.Decision);
                Assert.Equal(DecisionOutcome.Allow, last.Decision.Outcome);
                Assert.True(last.OfflineMode);
                time.Advance(TimeSpan.FromSeconds(1));
            }

            // Attempt drain while offline: events stay Pending and nothing hits downstream target.
            var offlineDrain = await syncBeforeRestart.DrainOnceAsync();
            Assert.Equal(2, offlineDrain.DeferredOffline);
            Assert.Equal(0, offlineDrain.Sent);
            Assert.Empty(target.DeliveredMessages);

            var offlineCounts = await storeBeforeRestart.GetOutboxCountsAsync();
            Assert.Equal(new OutboxCounts(Pending: 2, Sent: 0, DeadLetter: 0), offlineCounts);
        }

        // Phase B: Open a brand-new SqliteEdgeStore on the same .db file, reconnect network, and drain immediately.
        using (var storeAfterRestart = CreateStore())
        {
            await storeAfterRestart.InitializeAsync();
            var passagesAfterRestart = await storeAfterRestart.GetRecentPassagesAsync();
            Assert.Equal(2, passagesAfterRestart.Count);
            Assert.All(passagesAfterRestart, p => Assert.True(p.OfflineMode));

            networkToggle.SetOffline(false);

            using var syncAfterRestart = new OutboxSyncService(
                storeAfterRestart,
                target,
                networkToggle,
                new SyncRetryPolicy(nextDouble: () => 0.5),
                NullLogger<OutboxSyncService>.Instance,
                timeProvider: time);

            var reset = await syncAfterRestart.TriggerImmediateDrainAsync();
            Assert.Equal(2, reset);

            var onlineDrain = await syncAfterRestart.DrainOnceAsync();
            Assert.Equal(2, onlineDrain.Sent);
            Assert.Equal(2, target.DeliveredMessages.Count);
            Assert.Equal(2, target.DeliveredMessages.Select(m => m.IdempotencyKey).Distinct().Count());

            // Second drain must be a no-op (zero duplicates).
            var secondDrain = await syncAfterRestart.DrainOnceAsync();
            Assert.Equal(0, secondDrain.Processed);
            Assert.Equal(2, target.DeliveredMessages.Count);

            var finalCounts = await storeAfterRestart.GetOutboxCountsAsync();
            Assert.Equal(new OutboxCounts(Pending: 0, Sent: 2, DeadLetter: 0), finalCounts);
        }
    }

    [Fact]
    public async Task IntermittentHttp503_RetriesWithSameIdempotencyKeyAndTransitionsToDeadLetterOnMaxAttempts()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 30, 0, TimeSpan.Zero));
        using var store = CreateStore();
        await store.InitializeAsync();

        var passageId1 = Guid.CreateVersion7(time.GetUtcNow());
        var eventId1 = Guid.CreateVersion7(time.GetUtcNow());
        var idempotencyKey1 = $"GATE-N1:{passageId1:D}";

        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(
                passageId1, "GATE-N1", "ABC1D23", Domain.Plates.PlateFormat.Mercosul,
                VehicleType.Standard, DecisionOutcome.Allow, 0.95, 3, false, default, time.GetUtcNow()),
            new OutboxMessage(
                eventId1, idempotencyKey1, "VehicleAdmitted", "{}", OutboxStatus.Pending,
                0, MaxAttempts: 3, time.GetUtcNow(), null, time.GetUtcNow(), null));

        var flakyTarget = new FlakySyncTarget(failuresBeforeSuccess: 2);
        using var syncService = new OutboxSyncService(
            store,
            flakyTarget,
            new NetworkFaultToggle(),
            new SyncRetryPolicy(baseDelay: TimeSpan.FromSeconds(1), nextDouble: () => 0.5),
            NullLogger<OutboxSyncService>.Instance,
            timeProvider: time);

        // Attempt 1 -> 503 retry (1s backoff)
        var d1 = await syncService.DrainOnceAsync();
        Assert.Equal(1, d1.Retried);
        Assert.Equal(0, d1.Sent);

        // Before backoff elapses -> not due yet
        time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(0, (await syncService.DrainOnceAsync()).Processed);

        // Attempt 2 -> 503 retry (2s backoff)
        time.Advance(TimeSpan.FromMilliseconds(600));
        var d2 = await syncService.DrainOnceAsync();
        Assert.Equal(1, d2.Retried);

        // Attempt 3 -> 200 OK with the exact same IdempotencyKey
        time.Advance(TimeSpan.FromSeconds(3));
        var d3 = await syncService.DrainOnceAsync();
        Assert.Equal(1, d3.Sent);
        Assert.Equal(3, flakyTarget.ReceivedKeys.Count);
        Assert.All(flakyTarget.ReceivedKeys, k => Assert.Equal(idempotencyKey1, k));

        // Now verify DeadLetter transition when max_attempts is exhausted, followed by DeadLetter replay.
        var passageId2 = Guid.CreateVersion7(time.GetUtcNow());
        var eventId2 = Guid.CreateVersion7(time.GetUtcNow());
        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(
                passageId2, "GATE-N1", "BAD0X99", Domain.Plates.PlateFormat.Mercosul,
                VehicleType.Standard, DecisionOutcome.DenyBlacklisted, 0.94, 3, false, default, time.GetUtcNow()),
            new OutboxMessage(
                eventId2, $"GATE-N1:{passageId2:D}", "VehicleDenied", "{}", OutboxStatus.Pending,
                0, MaxAttempts: 2, time.GetUtcNow(), null, time.GetUtcNow(), null));

        var alwaysFailTarget = new FlakySyncTarget(failuresBeforeSuccess: 100);
        using var dlqSyncService = new OutboxSyncService(
            store,
            alwaysFailTarget,
            new NetworkFaultToggle(),
            new SyncRetryPolicy(baseDelay: TimeSpan.FromSeconds(1), nextDouble: () => 0.5),
            NullLogger<OutboxSyncService>.Instance,
            timeProvider: time);

        Assert.Equal(1, (await dlqSyncService.DrainOnceAsync()).Retried);
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, (await dlqSyncService.DrainOnceAsync()).DeadLettered);

        var countsDlq = await store.GetOutboxCountsAsync();
        Assert.Equal(new OutboxCounts(Pending: 0, Sent: 1, DeadLetter: 1), countsDlq);

        var replayed = await store.ReplayDeadLettersAsync(time.GetUtcNow());
        Assert.Equal(1, replayed);

        var recovered = await syncService.DrainOnceAsync();
        Assert.Equal(1, recovered.Sent);
        Assert.Equal(new OutboxCounts(Pending: 0, Sent: 2, DeadLetter: 0), await store.GetOutboxCountsAsync());
    }

    private SqliteEdgeStore CreateStore() =>
        new(new SqliteConnectionFactory(new SqliteStorageOptions { DatabasePath = _dbPath }));

    private sealed class RecordingBarrierActuator : IBarrierActuator
    {
        public ConcurrentBag<GateDecision> Actuations { get; } = [];

        public ValueTask ActuateAsync(GateDecision decision, CancellationToken cancellationToken = default)
        {
            Actuations.Add(decision);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingSyncTarget : ISyncTarget
    {
        public string TargetName => "RecordingSink";
        public List<OutboxMessage> DeliveredMessages { get; } = [];

        public Task<SyncDispatchResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            DeliveredMessages.Add(message);
            return Task.FromResult(new SyncDispatchResult(true));
        }
    }

    private sealed class FlakySyncTarget : ISyncTarget
    {
        private int _remainingFailures;

        public FlakySyncTarget(int failuresBeforeSuccess) => _remainingFailures = failuresBeforeSuccess;

        public string TargetName => "FlakyHttp503Sink";
        public List<string> ReceivedKeys { get; } = [];

        public Task<SyncDispatchResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
        {
            ReceivedKeys.Add(message.IdempotencyKey);
            if (_remainingFailures > 0)
            {
                _remainingFailures--;
                return Task.FromResult(new SyncDispatchResult(false, "HTTP 503 Service Unavailable", IsRetryable: true));
            }

            return Task.FromResult(new SyncDispatchResult(true));
        }
    }
}
