using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
using GateSight.Storage.Sqlite;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GateSight.IntegrationTests.Regression;

[Trait("TestLevel", "Integration")]
public sealed class ConfirmationRegressionMaintenanceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public ConfirmationRegressionMaintenanceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-reg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "regression.db");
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
    [Trait("TestType", "Confirmation")]
    [Trait("TestTechnique", "WhiteBox")]
    public void CONF01_EmptyFrozenPolicyCache_SupportsAlternateSpanLookupWithoutThrowing()
    {
        var cache = new FrozenPolicyCache();
        Assert.False(cache.TryGetPolicy("ABC1D23".AsSpan(), out _));

        cache.ReplaceAll(Array.Empty<PlatePolicy>());
        Assert.False(cache.TryGetPolicy("ABC1D23".AsSpan(), out _));
    }

    [Fact]
    [Trait("TestType", "Confirmation")]
    [Trait("TestTechnique", "BlackBox")]
    public async Task CONF02_DeferredHostConfigurationBinding_HonorsRuntimeConfigurationOverrides()
    {
        using var factory = CreateFactory(seedDemo: false, apiKey: "override-key", gateMode: "OpenVisitorAllowed");
        using var client = factory.CreateClient();

        var policies = await client.GetFromJsonAsync<JsonElement>("/api/policies");
        Assert.Equal(0, policies.GetProperty("count").GetInt32());

        var unauth = await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = true });
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        var unauthGate = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-CONF",
            plate = "NEW8B44",
            frameCount = 3,
            includeImageDataUrl = false
        });
        Assert.Equal(HttpStatusCode.Unauthorized, unauthGate.StatusCode);

        using var authGateReq = new HttpRequestMessage(HttpMethod.Post, "/api/gate/simulate/vehicle")
        {
            Content = JsonContent.Create(new
            {
                gateId = "GATE-CONF",
                plate = "NEW8B44",
                frameCount = 3,
                includeImageDataUrl = false
            })
        };
        authGateReq.Headers.Add("X-Api-Key", "override-key");
        var openVisitor = await client.SendAsync(authGateReq);
        var json = await openVisitor.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Allow", json.GetProperty("decision").GetString());
        Assert.Equal("OpenVisitorMode", json.GetProperty("reason").GetString());
    }

    [Fact]
    [Trait("TestType", "Confirmation")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task CONF03_SimulatedOutage_DoesNotExhaustMaxAttemptsOrMoveEventsToDeadLetter()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero));
        using var store = CreateStore();
        await store.InitializeAsync();

        var passageId = Guid.CreateVersion7(time.GetUtcNow());
        var eventId = Guid.CreateVersion7(time.GetUtcNow());
        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(passageId, "G1", "ABC1D23", PlateFormat.Mercosul, VehicleType.EV, DecisionOutcome.Allow, 0.95, 3, true, default, time.GetUtcNow()),
            new OutboxMessage(eventId, $"G1:{passageId:D}", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, MaxAttempts: 2, time.GetUtcNow(), null, time.GetUtcNow(), null));

        var toggle = new NetworkFaultToggle();
        toggle.SetOffline(true);

        using var sync = new OutboxSyncService(
            store,
            new StubSuccessTarget(),
            toggle,
            new SyncRetryPolicy(baseDelay: TimeSpan.FromSeconds(1), nextDouble: () => 0.5),
            NullLogger<OutboxSyncService>.Instance,
            timeProvider: time);

        for (var i = 0; i < 5; i++)
        {
            await sync.DrainOnceAsync();
            time.Advance(TimeSpan.FromSeconds(40));
        }

        var counts = await store.GetOutboxCountsAsync();
        Assert.Equal(new OutboxCounts(Pending: 1, Sent: 0, DeadLetter: 0), counts);
    }

    [Fact]
    [Trait("TestType", "Regression")]
    [Trait("TestTechnique", "BlackBox")]
    public void REG01_Position4Disambiguation_NeverMutatesMercosulIntoLegacyOrViceVersa()
    {
        var mercosul = MercosulPlateNormalizer.Normalize("ABC1O23".AsSpan(), 0.95);
        var legacy = MercosulPlateNormalizer.Normalize("ABC1023".AsSpan(), 0.95);

        Assert.True(mercosul.IsValid);
        Assert.Equal("ABC1O23", mercosul.NormalizedPlate);
        Assert.Equal(PlateFormat.Mercosul, mercosul.Format);
        Assert.Equal(0, mercosul.CorrectionCount);

        Assert.True(legacy.IsValid);
        Assert.Equal("ABC1023", legacy.NormalizedPlate);
        Assert.Equal(PlateFormat.Legacy, legacy.Format);
        Assert.Equal(0, legacy.CorrectionCount);
    }

    [Fact]
    [Trait("TestType", "Regression")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task REG02_SqliteAtomicTransaction_RollsBackPassageWhenOutboxIdempotencyKeyCollides()
    {
        var now = new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero);
        using var store = CreateStore();
        await store.InitializeAsync();

        var p1 = Guid.CreateVersion7(now);
        var e1 = Guid.CreateVersion7(now);
        const string sharedKey = "GATE-REG:collision-key";

        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(p1, "GATE-REG", "ABC1D23", PlateFormat.Mercosul, VehicleType.EV, DecisionOutcome.Allow, 0.95, 3, false, default, now),
            new OutboxMessage(e1, sharedKey, "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, now, null, now, null));

        var p2 = Guid.CreateVersion7(now.AddSeconds(1));
        var e2 = Guid.CreateVersion7(now.AddSeconds(1));
        await Assert.ThrowsAsync<SqliteException>(() => store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(p2, "GATE-REG", "XYZ9K88", PlateFormat.Mercosul, VehicleType.SUV, DecisionOutcome.Allow, 0.95, 3, false, default, now.AddSeconds(1)),
            new OutboxMessage(e2, sharedKey, "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, now.AddSeconds(1), null, now.AddSeconds(1), null)));

        var passages = await store.GetRecentPassagesAsync();
        var single = Assert.Single(passages);
        Assert.Equal(p1, single.PassageId);
    }

    [Fact]
    [Trait("TestType", "Maintenance")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task MAINT01_RepeatedSchemaInitialization_IsIdempotentAndPreservesExistingData()
    {
        var now = new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero);
        using var store = CreateStore();
        await store.InitializeAsync();

        await store.UpsertPolicyAsync(new PlatePolicy("MNT1A23", AccessRule.Vip, VehicleType.EV, UpdatedAtUtc: now));
        var passageId = Guid.CreateVersion7(now);
        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(passageId, "GATE-M1", "MNT1A23", PlateFormat.Mercosul, VehicleType.EV, DecisionOutcome.Allow, 0.96, 3, false, default, now),
            new OutboxMessage(Guid.CreateVersion7(now), $"GATE-M1:{passageId:D}", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, now, null, now, null));

        await store.InitializeAsync();
        await store.InitializeAsync();

        Assert.Single(await store.LoadPoliciesAsync());
        Assert.Single(await store.GetRecentPassagesAsync());
        Assert.Equal(new OutboxCounts(Pending: 1, Sent: 0, DeadLetter: 0), await store.GetOutboxCountsAsync());
    }

    [Fact]
    [Trait("TestType", "Maintenance")]
    [Trait("TestTechnique", "BlackBox")]
    public async Task MAINT02_DeadLetterReplayEndpoint_RestoresFailedEventsToPendingAndDrains()
    {
        var now = DateTimeOffset.UtcNow;
        using (var seedStore = CreateStore())
        {
            await seedStore.InitializeAsync();
            var passageId = Guid.CreateVersion7(now);
            var eventId = Guid.CreateVersion7(now);
            await seedStore.RecordPassageAndOutboxAsync(
                new GatePassageRecord(passageId, "GATE-DLQ", "ABC1D23", PlateFormat.Mercosul, VehicleType.EV, DecisionOutcome.Allow, 0.94, 3, false, default, now),
                new OutboxMessage(eventId, $"GATE-DLQ:{passageId:D}", "VehicleAdmitted", "{}", OutboxStatus.DeadLetter, 10, 10, now, "HTTP 503", now, null));
        }

        using var factory = CreateFactory(seedDemo: false);
        using var client = factory.CreateClient();

        var before = await client.GetFromJsonAsync<JsonElement>("/api/sync/outbox");
        Assert.Equal(1, before.GetProperty("deadLetter").GetInt32());

        var replay = await client.PostAsync("/api/sync/dead-letter/replay", null);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var replayJson = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, replayJson.GetProperty("replayedCount").GetInt32());

        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        var drained = false;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var after = await client.GetFromJsonAsync<JsonElement>("/api/sync/outbox");
            if (after.GetProperty("deadLetter").GetInt32() == 0 && after.GetProperty("sent").GetInt32() == 1)
            {
                drained = true;
                break;
            }

            await Task.Delay(50);
        }

        Assert.True(drained, "Replayed dead-letter event was not drained by OutboxSyncWorker.");
    }

    [Fact]
    [Trait("TestType", "Maintenance")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task MAINT03_WalRetentionCleanup_DeletesOnlyOldSentOutboxAndRunsTruncateCheckpoint()
    {
        var now = new DateTimeOffset(2026, 11, 27, 22, 0, 0, TimeSpan.Zero);
        using var store = CreateStore();
        await store.InitializeAsync();

        var oldSentTime = now.AddDays(-10);
        var recentSentTime = now.AddDays(-1);

        var oldSentPassage = Guid.CreateVersion7(oldSentTime);
        var oldSentEvent = Guid.CreateVersion7(oldSentTime);
        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(oldSentPassage, "G1", "AAA1A11", PlateFormat.Mercosul, VehicleType.Standard, DecisionOutcome.Allow, 0.95, 3, false, default, oldSentTime),
            new OutboxMessage(oldSentEvent, $"G1:{oldSentPassage:D}", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, oldSentTime, null, oldSentTime, null));
        await store.MarkOutboxSentAsync(oldSentEvent, oldSentTime);

        var recentSentPassage = Guid.CreateVersion7(recentSentTime);
        var recentSentEvent = Guid.CreateVersion7(recentSentTime);
        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(recentSentPassage, "G1", "BBB2B22", PlateFormat.Mercosul, VehicleType.Standard, DecisionOutcome.Allow, 0.95, 3, false, default, recentSentTime),
            new OutboxMessage(recentSentEvent, $"G1:{recentSentPassage:D}", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, recentSentTime, null, recentSentTime, null));
        await store.MarkOutboxSentAsync(recentSentEvent, recentSentTime);

        var pendingPassage = Guid.CreateVersion7(oldSentTime);
        var pendingEvent = Guid.CreateVersion7(oldSentTime);
        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(pendingPassage, "G1", "CCC3C33", PlateFormat.Mercosul, VehicleType.Standard, DecisionOutcome.Allow, 0.95, 3, true, default, oldSentTime),
            new OutboxMessage(pendingEvent, $"G1:{pendingPassage:D}", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, oldSentTime, null, oldSentTime, null));

        var dlqPassage = Guid.CreateVersion7(oldSentTime);
        var dlqEvent = Guid.CreateVersion7(oldSentTime);
        await store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(dlqPassage, "G1", "DDD4D44", PlateFormat.Mercosul, VehicleType.Standard, DecisionOutcome.Allow, 0.95, 3, false, default, oldSentTime),
            new OutboxMessage(dlqEvent, $"G1:{dlqPassage:D}", "VehicleAdmitted", "{}", OutboxStatus.DeadLetter, 10, 10, oldSentTime, "HTTP 400", oldSentTime, null));

        var cleanup = await store.CleanupSentOutboxAndCheckpointAsync(
            olderThanUtc: now.AddDays(-7),
            passagesOlderThanUtc: now.AddDays(-5));
        Assert.Equal(1, cleanup.DeletedSentOutboxRows);
        Assert.Equal(3, cleanup.DeletedPassageRows);
        Assert.True(cleanup.CheckpointExecuted);

        var counts = await store.GetOutboxCountsAsync();
        Assert.Equal(new OutboxCounts(Pending: 1, Sent: 1, DeadLetter: 1), counts);
        Assert.Single(await store.GetRecentPassagesAsync());
    }

    [Fact]
    [Trait("TestType", "Regression")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task REG03_PersistedSqliteCommitLatencyAtomicPolicyVersionAndNormalizedDelete_RemainConsistent()
    {
        using var factory = CreateFactory(seedDemo: true);
        using var client = factory.CreateClient();

        var sim = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-LAT",
            plate = "ABC1D23",
            frameCount = 3,
            includeImageDataUrl = false
        });
        Assert.Equal(HttpStatusCode.OK, sim.StatusCode);

        var passagesJson = await client.GetFromJsonAsync<JsonElement>("/api/gate/passages?limit=5");
        var firstPassage = passagesJson.GetProperty("items")[0];
        var timings = firstPassage.GetProperty("stageTimings");
        Assert.True(timings.GetProperty("sqliteCommitMs").GetDouble() > 0.0);
        Assert.True(timings.GetProperty("totalMs").GetDouble() > timings.GetProperty("preprocessMs").GetDouble());

        var put1 = await client.PutAsJsonAsync("/api/policies/VER1A23", new { accessRule = "Authorized", ownerLabel = "<script>alert(1)</script>" });
        var put2 = await client.PutAsJsonAsync("/api/policies/VER1A23", new { accessRule = "Vip", ownerLabel = "Updated" });
        Assert.Equal(1, (await put1.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32());
        Assert.Equal(2, (await put2.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetInt32());

        var delFormatted = await client.DeleteAsync("/api/policies/VER%201A23");
        Assert.Equal(HttpStatusCode.NoContent, delFormatted.StatusCode);
    }

    [Fact]
    [Trait("TestType", "Regression")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task REG04_StrictAuditFirstModeAndConcurrentBulkPlusSinglePolicySync_MaintainInvariants()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 28, 18, 0, 0, TimeSpan.Zero));
        var cache = new FrozenPolicyCache([new PlatePolicy("SEC1A23", AccessRule.Authorized, VehicleType.EV)]);
        var engine = new DeterministicAnprEngine();
        await engine.WarmupAsync();
        var generator = new SyntheticPlateFrameGenerator();

        var failClosedActuator = new CountingActuator();
        var failClosedPipeline = new GateProcessingPipeline(
            engine,
            new MultiFrameConsensusAggregator(new ConsensusOptions { MinVotesRequired = 1, MinWeightedScore = 0.80 }, time),
            new GateDecisionEngine(cache, new AntiPassbackGuard(timeProvider: time), timeProvider: time),
            new ThrowingStorage(),
            new NetworkFaultToggle(),
            failClosedActuator,
            timeProvider: time,
            requireAuditBeforeOpen: true);

        await Assert.ThrowsAsync<IOException>(() =>
            failClosedPipeline.ProcessFrameAsync(generator.GenerateFrame("GATE-STRICT", "SEC1A23", time.GetUtcNow())));
        Assert.Equal(0, failClosedActuator.Count);

        using var factory = CreateFactory(seedDemo: false);
        using var client = factory.CreateClient();

        var concurrentWrites = new List<Task<HttpResponseMessage>>();
        for (var i = 0; i < 8; i++)
        {
            var idx = i;
            concurrentWrites.Add(client.PostAsJsonAsync("/api/policies/bulk", new
            {
                items = new[]
                {
                    new { plate = $"LNR{idx}A11", accessRule = "Authorized", vehicleType = "EV", ownerLabel = $"Batch {idx}" }
                }
            }));
            concurrentWrites.Add(client.PutAsJsonAsync($"/api/policies/SNG{idx}B22", new
            {
                accessRule = "Vip",
                vehicleType = "SUV",
                ownerLabel = $"Single {idx}"
            }));
        }

        var writeResults = await Task.WhenAll(concurrentWrites);
        Assert.All(writeResults, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));

        var l2Policies = await factory.Services.GetRequiredService<IEdgeStorage>().LoadPoliciesAsync();
        var l1Policies = factory.Services.GetRequiredService<IPolicyCache>().GetAll();
        Assert.Equal(l2Policies.Count, l1Policies.Count);
        Assert.Equal(16, l1Policies.Count);

        var channel = factory.Services.GetRequiredService<FrameIngestionChannel>();
        channel.Complete();
        var closedEnqueue = await client.PostAsJsonAsync("/api/gate/frames/async", new { gateId = "G1", plateHint = "ABC1D23" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, closedEnqueue.StatusCode);
    }

    [Fact]
    [Trait("TestType", "Regression")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task REG05_SingleProcessDbLockAndAtomicOutboxLeaseClaim_PreventSplitBrainAndDuplicateClaims()
    {
        var lockDbPath = Path.Combine(_tempDir, "single-process.db");
        using (var primaryStore = new SqliteEdgeStore(new SqliteConnectionFactory(new SqliteStorageOptions { DatabasePath = lockDbPath })))
        {
            await primaryStore.InitializeAsync();

            using var competingStore = new SqliteEdgeStore(new SqliteConnectionFactory(new SqliteStorageOptions { DatabasePath = lockDbPath }));
            await Assert.ThrowsAsync<IOException>(() => competingStore.InitializeAsync());
        }

        using (var reopenedStore = new SqliteEdgeStore(new SqliteConnectionFactory(new SqliteStorageOptions { DatabasePath = lockDbPath })))
        {
            await reopenedStore.InitializeAsync();

            var now = new DateTimeOffset(2026, 11, 28, 18, 20, 0, TimeSpan.Zero);
            for (var i = 0; i < 2; i++)
            {
                var passageId = Guid.CreateVersion7(now.AddMilliseconds(i));
                var eventId = Guid.CreateVersion7(now.AddMilliseconds(i));
                await reopenedStore.RecordPassageAndOutboxAsync(
                    new GatePassageRecord(passageId, "GATE-LSE", "ABC1D23", PlateFormat.Mercosul, VehicleType.EV, DecisionOutcome.Allow, 0.95, 3, false, default, now),
                    new OutboxMessage(eventId, $"GATE-LSE:{passageId:D}", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, now, null, now, null));
            }

            var claimTasks = await Task.WhenAll(
                reopenedStore.GetDueOutboxMessagesAsync(now, 20),
                reopenedStore.GetDueOutboxMessagesAsync(now, 20));

            Assert.Equal(2, claimTasks[0].Count + claimTasks[1].Count);
            Assert.Empty(claimTasks[0].Select(m => m.EventId).Intersect(claimTasks[1].Select(m => m.EventId)));

            Assert.Empty(await reopenedStore.GetDueOutboxMessagesAsync(now.AddSeconds(5), 20));
            var expiredLease = await reopenedStore.GetDueOutboxMessagesAsync(now.AddSeconds(31), 20);
            Assert.Equal(2, expiredLease.Count);
        }
    }

    private SqliteEdgeStore CreateStore() =>
        new(new SqliteConnectionFactory(new SqliteStorageOptions { DatabasePath = _dbPath }));

    private WebApplicationFactory<Program> CreateFactory(
        bool seedDemo = true,
        string? apiKey = null,
        string gateMode = "StrictWhitelistOnly") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DatabasePath"] = _dbPath,
                    ["Storage:SeedDemoPolicies"] = seedDemo.ToString(),
                    ["Gate:Mode"] = gateMode,
                    ["Sync:PollIntervalMs"] = "50",
                    ["Security:ApiKey"] = apiKey ?? string.Empty
                });
            });
        });

    private sealed class StubSuccessTarget : ISyncTarget
    {
        public string TargetName => "StubSuccess";

        public Task<SyncDispatchResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SyncDispatchResult(true));
    }

    private sealed class CountingActuator : IBarrierActuator
    {
        public int Count { get; private set; }

        public ValueTask ActuateAsync(GateDecision decision, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ThrowingStorage : IEdgeStorage
    {
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<PlatePolicy>> LoadPoliciesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PlatePolicy>>([]);
        public Task<PlatePolicy> UpsertPolicyAsync(PlatePolicy policy, CancellationToken cancellationToken = default) => Task.FromResult(policy);
        public Task<int> BulkUpsertPoliciesAsync(IReadOnlyList<PlatePolicy> policies, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<bool> DeletePolicyAsync(string normalizedPlate, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task RecordPassageAndOutboxAsync(GatePassageRecord passage, OutboxMessage? outboxMessage, CancellationToken cancellationToken = default) =>
            throw new IOException("Simulated flash storage write failure");
        public Task<IReadOnlyList<GatePassageRecord>> GetRecentPassagesAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GatePassageRecord>>([]);
        public Task<IReadOnlyList<OutboxMessage>> GetDueOutboxMessagesAsync(DateTimeOffset utcNow, int batchSize = 20, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<OutboxMessage>>([]);
        public Task<IReadOnlyList<OutboxMessage>> GetRecentOutboxMessagesAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<OutboxMessage>>([]);
        public Task<OutboxCounts> GetOutboxCountsAsync(CancellationToken cancellationToken = default) => Task.FromResult(default(OutboxCounts));
        public Task MarkOutboxSentAsync(Guid eventId, DateTimeOffset sentAtUtc, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkOutboxRetryAsync(Guid eventId, int attemptCount, DateTimeOffset nextAttemptUtc, string error, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MarkOutboxDeadLetterAsync(Guid eventId, int attemptCount, string error, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> ResetPendingAttemptsToNowAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<int> ReplayDeadLettersAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<RetentionCleanupResult> CleanupSentOutboxAndCheckpointAsync(DateTimeOffset olderThanUtc, CancellationToken cancellationToken = default, DateTimeOffset? passagesOlderThanUtc = null) =>
            Task.FromResult(default(RetentionCleanupResult));
    }
}
