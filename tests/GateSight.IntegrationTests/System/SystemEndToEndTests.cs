using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Policies;
using GateSight.Edge.Api.Integrations;
using GateSight.Edge.Api.Services;
using GateSight.Edge.Api.Streaming;
using GateSight.Edge.Api.Workers;
using GateSight.Inference.Synthetic;
using GateSight.Storage.Cache;
using GateSight.Storage.Sqlite;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GateSight.IntegrationTests.System;

[Trait("TestLevel", "System")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class SystemEndToEndTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public SystemEndToEndTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-sys-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "system.db");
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
    public async Task System_RawFrameSubmissionAndValidation_ProcessesValidFramesAndRejectsCorruptPayloads()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var badBase64 = await client.PostAsJsonAsync("/api/gate/frames", new
        {
            gateId = "GATE-SYS",
            rgb24Base64 = "%%%not-base64%%%"
        });
        Assert.Equal(HttpStatusCode.BadRequest, badBase64.StatusCode);
        Assert.Equal("application/problem+json", badBase64.Content.Headers.ContentType?.MediaType);

        var badDims = await client.PostAsJsonAsync("/api/gate/frames", new
        {
            gateId = "GATE-SYS",
            rgb24Base64 = Convert.ToBase64String(new byte[12]),
            width = 100,
            height = 100
        });
        Assert.Equal(HttpStatusCode.BadRequest, badDims.StatusCode);

        var rawRgb = Convert.ToBase64String(new byte[16 * 16 * 3]);
        JsonElement lastFrame = default;
        for (var i = 0; i < 3; i++)
        {
            var res = await client.PostAsJsonAsync("/api/gate/frames", new
            {
                gateId = "GATE-RAW",
                plateHint = "ABC1D23",
                rgb24Base64 = rawRgb,
                width = 16,
                height = 16
            });
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            lastFrame = await res.Content.ReadFromJsonAsync<JsonElement>();
        }

        Assert.Equal("Reached", lastFrame.GetProperty("consensusStatus").GetString());
        Assert.Equal("Allow", lastFrame.GetProperty("decision").GetString());
        Assert.True(lastFrame.GetProperty("barrierOpened").GetBoolean());
    }

    [Fact]
    public async Task System_TrafficBurstAndOfflineRecovery_DrainsAllOutboxEventsViaBackgroundWorker()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = true })).StatusCode);

        var burstRes = await client.PostAsJsonAsync("/api/gate/simulate/burst", new
        {
            gateId = "GATE-BURST",
            vehicleCount = 10,
            includeImageDataUrl = false
        });
        Assert.Equal(HttpStatusCode.OK, burstRes.StatusCode);
        var burstJson = await burstRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(10, burstJson.GetProperty("vehiclesSimulated").GetInt32());

        var passages = await client.GetFromJsonAsync<JsonElement>("/api/gate/passages?limit=50");
        Assert.True(passages.GetProperty("count").GetInt32() >= 8);

        var outboxOffline = await client.GetFromJsonAsync<JsonElement>("/api/sync/outbox");
        var pendingOffline = outboxOffline.GetProperty("pending").GetInt32();
        Assert.True(pendingOffline >= 8);
        Assert.Equal(0, outboxOffline.GetProperty("sent").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = false })).StatusCode);

        var drained = await PollUntilAsync(async () =>
        {
            var outbox = await client.GetFromJsonAsync<JsonElement>("/api/sync/outbox");
            return outbox.GetProperty("pending").GetInt32() == 0 &&
                   outbox.GetProperty("sent").GetInt32() >= pendingOffline;
        }, TimeSpan.FromSeconds(5));

        Assert.True(drained, "Background OutboxSyncWorker failed to drain queued offline events after reconnect.");

        var state = await client.GetFromJsonAsync<JsonElement>("/api/gate/state");
        Assert.Equal(0, state.GetProperty("outbox").GetProperty("pending").GetInt32());
        Assert.True(state.GetProperty("metrics").GetProperty("framesProcessed").GetInt64() >= 30);
    }

    [Fact]
    public async Task System_ParkMeshSyncMode_ForwardsAdmittedVehicleThroughFullEdgePipeline()
    {
        var parkMeshRequests = new List<string>();
        var handler = new CaptureHttpHandler(async (req, ct) =>
        {
            var body = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : string.Empty;
            parkMeshRequests.Add($"{req.Method} {req.RequestUri} | Tenant={req.Headers.GetValues("X-Tenant-Id").First()} | {body}");
            return new HttpResponseMessage(HttpStatusCode.Created);
        });

        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DatabasePath"] = _dbPath,
                    ["Storage:SeedDemoPolicies"] = "true",
                    ["Sync:Target"] = "ParkMesh",
                    ["Sync:PollIntervalMs"] = "50",
                    ["Sync:ParkMesh:BaseUrl"] = "http://parkmesh.local:5150",
                    ["Sync:ParkMesh:TenantId"] = "shopping-norte"
                });
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISyncTarget>();
                services.AddSingleton<ISyncTarget>(_ => new ParkMeshAllocationSyncTarget(
                    new HttpClient(handler),
                    new ParkMeshSyncOptions
                    {
                        BaseUrl = "http://parkmesh.local:5150",
                        TenantId = "shopping-norte",
                        DefaultLeaseSeconds = 90
                    }));
            });
        });

        using var client = factory.CreateClient();

        var sim = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-PM",
            plate = "ABC1D23",
            frameCount = 3,
            includeImageDataUrl = false
        });
        Assert.Equal(HttpStatusCode.OK, sim.StatusCode);

        var forwarded = await PollUntilAsync(
            () => Task.FromResult(parkMeshRequests.Count == 1),
            TimeSpan.FromSeconds(5));

        Assert.True(forwarded, "Expected VehicleAdmitted event to be forwarded to ParkMesh endpoint.");
        Assert.Contains("http://parkmesh.local:5150/api/parking/allocations", parkMeshRequests[0]);
        Assert.Contains("Tenant=shopping-norte", parkMeshRequests[0]);
        Assert.Contains("GS-ABC1D23-", parkMeshRequests[0]);
    }

    [Fact]
    public async Task System_AsyncFrameIngestionChannel_ConsumesFramesInBackgroundAndPersistsPassage()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            var res = await client.PostAsJsonAsync("/api/gate/frames/async", new
            {
                gateId = "GATE-ASYNC",
                plateHint = "ABC1D23",
                includeImageDataUrl = false
            });
            Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        }

        var persisted = await PollUntilAsync(async () =>
        {
            var passages = await client.GetFromJsonAsync<JsonElement>("/api/gate/passages?limit=10");
            return passages.GetProperty("count").GetInt32() == 1;
        }, TimeSpan.FromSeconds(5));

        Assert.True(persisted, "FrameConsumerWorker did not persist consensus passage from BoundedChannel.");
    }

    [Fact]
    [Trait("TestLevel", "Integration")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task FrameConsumerWorker_GracefulShutdown_DrainsQueuedFramesBeforeExiting()
    {
        using var store = new SqliteEdgeStore(new SqliteConnectionFactory(new SqliteStorageOptions { DatabasePath = _dbPath }));
        await store.InitializeAsync();

        var cache = new FrozenPolicyCache([new PlatePolicy("GRC1A23", AccessRule.Authorized, VehicleType.EV)]);
        var engine = new DeterministicAnprEngine();
        await engine.WarmupAsync();

        var toggle = new NetworkFaultToggle();
        using var metrics = new PipelineMetrics();
        var channel = new FrameIngestionChannel(16, metrics);
        var pipeline = new GateProcessingPipeline(
            engine,
            new MultiFrameConsensusAggregator(new ConsensusOptions()),
            new GateDecisionEngine(cache, new AntiPassbackGuard()),
            store,
            toggle);

        var generator = new SyntheticPlateFrameGenerator();
        var orchestrator = new GateOrchestratorService(
            pipeline,
            generator,
            new SimulatedBarrierActuator(),
            store,
            toggle,
            new OutboxSyncService(store, new LocalSinkTarget(), toggle, new SyncRetryPolicy(), NullLogger<OutboxSyncService>.Instance),
            metrics,
            new SseEventStreamHub(),
            TimeProvider.System);

        using var worker = new FrameConsumerWorker(channel, orchestrator, NullLogger<FrameConsumerWorker>.Instance);
        await worker.StartAsync(CancellationToken.None);

        var burst = generator.GenerateVehicleBurst("GATE-GRACE", "GRC1A23", DateTimeOffset.UtcNow, frameCount: 3);
        foreach (var frame in burst)
        {
            Assert.True(channel.TryEnqueue(frame));
        }

        await worker.StopAsync(CancellationToken.None);

        var passages = await store.GetRecentPassagesAsync(10);
        var single = Assert.Single(passages);
        Assert.Equal("GRC1A23", single.Plate);
        Assert.Equal(DecisionOutcome.Allow, single.Decision);
    }

    private WebApplicationFactory<Program> CreateFactory() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DatabasePath"] = _dbPath,
                    ["Storage:SeedDemoPolicies"] = "true",
                    ["Sync:PollIntervalMs"] = "50"
                });
            });
        });

    private static async Task<bool> PollUntilAsync(Func<Task<bool>> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return false;
    }

    private sealed class CaptureHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _fn;

        public CaptureHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) => _fn = fn;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _fn(request, cancellationToken);
    }
}
