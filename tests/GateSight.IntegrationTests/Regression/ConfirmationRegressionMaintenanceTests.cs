using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GateSight.Application.Abstractions;
using GateSight.Application.Sync;
using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using GateSight.Storage.Cache;
using GateSight.Storage.Sqlite;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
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

    // --- Confirmation Tests (verifying fixed defects stay resolved) ---

    [Fact]
    [Trait("TestType", "Confirmation")]
    [Trait("TestTechnique", "WhiteBox")]
    public void CONF01_EmptyFrozenPolicyCache_SupportsAlternateSpanLookupWithoutThrowing()
    {
        // Confirms fix for empty FrozenDictionary comparer mismatch with GetAlternateLookup<ReadOnlySpan<char>>.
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
        // Confirms fix for eager builder.Configuration reads ignoring WebApplicationFactory overrides.
        using var factory = CreateFactory(seedDemo: false, apiKey: "override-key", gateMode: "OpenVisitorAllowed");
        using var client = factory.CreateClient();

        var policies = await client.GetFromJsonAsync<JsonElement>("/api/policies");
        Assert.Equal(0, policies.GetProperty("count").GetInt32());

        var unauth = await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = true });
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        var openVisitor = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-CONF",
            plate = "NEW8B44",
            frameCount = 3,
            includeImageDataUrl = false
        });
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

    // --- Regression Tests ---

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

        // Second insert with distinct passageId but colliding outbox idempotency_key must roll back BOTH tables
        var p2 = Guid.CreateVersion7(now.AddSeconds(1));
        var e2 = Guid.CreateVersion7(now.AddSeconds(1));
        await Assert.ThrowsAsync<SqliteException>(() => store.RecordPassageAndOutboxAsync(
            new GatePassageRecord(p2, "GATE-REG", "XYZ9K88", PlateFormat.Mercosul, VehicleType.SUV, DecisionOutcome.Allow, 0.95, 3, false, default, now.AddSeconds(1)),
            new OutboxMessage(e2, sharedKey, "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, now.AddSeconds(1), null, now.AddSeconds(1), null)));

        var passages = await store.GetRecentPassagesAsync();
        var single = Assert.Single(passages);
        Assert.Equal(p1, single.PassageId);
    }

    // --- Maintenance Tests (schema upgrades, idempotency, clean deployment, DLQ recovery) ---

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

        // Re-running InitializeAsync (simulating binary upgrade / restart) preserves all tables cleanly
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
}
