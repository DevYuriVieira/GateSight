using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GateSight.Domain.Events;
using GateSight.Edge.Api.Integrations;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GateSight.IntegrationTests;

[Trait("TestLevel", "Integration")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class EdgeApiAndParkMeshTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public EdgeApiAndParkMeshTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "edge-api.db");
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
    public async Task EdgeApi_HealthOpenApiMetricsPoliciesAndSimulationFlow_WorkEndToEnd()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var readyJson = await ready.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ready", readyJson.GetProperty("status").GetString());
        Assert.Equal("wal", readyJson.GetProperty("sqliteJournalMode").GetString(), ignoreCase: true);

        var openApi = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);

        // Simulate vehicle with blurry frame + OCR confusion
        var simRes = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-N1",
            plate = "ABC1D23",
            frameCount = 4,
            injectBlurryFrames = 1,
            injectOcrConfusion = true,
            includeImageDataUrl = false
        });
        Assert.Equal(HttpStatusCode.OK, simRes.StatusCode);
        var simJson = await simRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(simJson.GetProperty("consensusReached").GetBoolean());
        Assert.Equal("ABC1D23", simJson.GetProperty("plate").GetString());
        Assert.Equal("Allow", simJson.GetProperty("decision").GetString());
        Assert.True(simJson.GetProperty("barrierOpened").GetBoolean());

        // Immediate repeat triggers anti-passback DebounceIgnored
        var repeatRes = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-N1",
            plate = "ABC1D23",
            frameCount = 3,
            includeImageDataUrl = false
        });
        var repeatJson = await repeatRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DebounceIgnored", repeatJson.GetProperty("decision").GetString());
        Assert.False(repeatJson.GetProperty("barrierOpened").GetBoolean());

        // Policy CRUD + RFC 9457 validation
        var invalidPolicy = await client.PutAsJsonAsync("/api/policies/INVALID", new { accessRule = "Authorized" });
        Assert.Equal(HttpStatusCode.BadRequest, invalidPolicy.StatusCode);
        Assert.Equal("application/problem+json", invalidPolicy.Content.Headers.ContentType?.MediaType);

        var upsertRes = await client.PutAsJsonAsync("/api/policies/TST5K99", new
        {
            accessRule = "Vip",
            vehicleType = "EV",
            ownerLabel = "Test VIP"
        });
        Assert.Equal(HttpStatusCode.OK, upsertRes.StatusCode);

        var deleteRes = await client.DeleteAsync("/api/policies/TST5K99");
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        var deleteMissing = await client.DeleteAsync("/api/policies/TST5K99");
        Assert.Equal(HttpStatusCode.NotFound, deleteMissing.StatusCode);

        // Prometheus metrics endpoint exposes GateSight counters/histograms
        var metricsRes = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsRes.StatusCode);
        var metricsBody = await metricsRes.Content.ReadAsStringAsync();
        Assert.Contains("gatesight_decisions_total", metricsBody);
        Assert.Contains("gatesight_pipeline_stage_duration_ms", metricsBody);

        // Visual console index served at root
        var uiRes = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, uiRes.StatusCode);
        var html = await uiRes.Content.ReadAsStringAsync();
        Assert.Contains("GateSight", html);
    }

    [Fact]
    public async Task EdgeApi_OfflineToggleAndSseStream_QueueAndBroadcastLiveEvents()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Cut network
        var offlineRes = await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = true });
        Assert.Equal(HttpStatusCode.OK, offlineRes.StatusCode);

        var simRes = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-OFF",
            plate = "VIP9Z99",
            frameCount = 3,
            includeImageDataUrl = false
        });
        var simJson = await simRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Allow", simJson.GetProperty("decision").GetString());
        Assert.True(simJson.GetProperty("offlineQueued").GetBoolean());

        var outboxOffline = await client.GetFromJsonAsync<JsonElement>("/api/sync/outbox");
        Assert.True(outboxOffline.GetProperty("offlineSimulated").GetBoolean());
        Assert.True(outboxOffline.GetProperty("pending").GetInt32() >= 1);

        // Reconnect triggers immediate drain
        var onlineRes = await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = false });
        Assert.Equal(HttpStatusCode.OK, onlineRes.StatusCode);

        // Verify SSE endpoint streams initial sync.state + metrics.tick frames cleanly
        using var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sseRequest = new HttpRequestMessage(HttpMethod.Get, "/api/gate/stream");
        using var sseResponse = await client.SendAsync(sseRequest, HttpCompletionOption.ResponseHeadersRead, sseCts.Token);
        Assert.Equal("text/event-stream", sseResponse.Content.Headers.ContentType?.MediaType);

        await using var stream = await sseResponse.Content.ReadAsStreamAsync(sseCts.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var line1 = await reader.ReadLineAsync(sseCts.Token);
        Assert.Equal("event: sync.state", line1);
    }

    [Fact]
    public async Task EdgeApi_ConfiguredApiKey_EnforcesUnauthorizedOnProtectedEndpoints()
    {
        using var factory = CreateFactory(apiKey: "edge-secret-123");
        using var client = factory.CreateClient();

        var unauth = await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = true });
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);
        Assert.Equal("application/problem+json", unauth.Content.Headers.ContentType?.MediaType);

        using var authReq = new HttpRequestMessage(HttpMethod.Post, "/api/sync/network-mode")
        {
            Content = JsonContent.Create(new { offline = true })
        };
        authReq.Headers.Add("X-Api-Key", "edge-secret-123");
        var authRes = await client.SendAsync(authReq);
        Assert.Equal(HttpStatusCode.OK, authRes.StatusCode);
    }

    [Fact]
    public async Task ParkMeshAllocationSyncTarget_TranslatesPayloadHeadersAndHandlesStatusCodes()
    {
        var capturedRequests = new List<(HttpRequestMessage Request, string Body)>();
        var statusQueue = new Queue<HttpStatusCode>([
            HttpStatusCode.Created,
            HttpStatusCode.Conflict,
            HttpStatusCode.ServiceUnavailable,
            HttpStatusCode.BadRequest
        ]);

        using var handler = new MockHttpMessageHandler(async (req, ct) =>
        {
            var body = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : string.Empty;
            capturedRequests.Add((req, body));
            return new HttpResponseMessage(statusQueue.Dequeue());
        });

        using var httpClient = new HttpClient(handler);
        var target = new ParkMeshAllocationSyncTarget(httpClient, new ParkMeshSyncOptions
        {
            BaseUrl = "http://localhost:5150",
            TenantId = "shopping-norte",
            ApiKey = "pm-secret",
            DefaultLeaseSeconds = 90,
            TimeoutMs = 2000
        });

        var eventId = Guid.Parse("019a2f3e-8b10-7c4d-9e11-2a3b4c5d6e7f");
        var payload = JsonSerializer.Serialize(new VehicleAdmittedEvent(
            eventId,
            Guid.NewGuid(),
            "GATE-N1",
            "ABC1D23",
            "Mercosul",
            "EV",
            0.94,
            "Allow",
            DateTimeOffset.UtcNow), new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var msg = new OutboxMessage(
            eventId,
            "GATE-N1:passage-1",
            "VehicleAdmitted",
            payload,
            OutboxStatus.Pending,
            0,
            10,
            DateTimeOffset.UtcNow,
            null,
            DateTimeOffset.UtcNow,
            null);

        // 201 Created -> Success
        var r1 = await target.SendAsync(msg);
        Assert.True(r1.IsSuccess);
        Assert.Equal("http://localhost:5150/api/parking/allocations", capturedRequests[0].Request.RequestUri?.ToString());
        Assert.Equal("shopping-norte", capturedRequests[0].Request.Headers.GetValues("X-Tenant-Id").Single());
        Assert.Equal("pm-secret", capturedRequests[0].Request.Headers.GetValues("X-Api-Key").Single());
        Assert.Equal("GATE-N1:passage-1", capturedRequests[0].Request.Headers.GetValues("Idempotency-Key").Single());
        Assert.Contains("\"vehicleSessionId\":\"GS-ABC1D23-019a2f3e\"", capturedRequests[0].Body);
        Assert.Contains("\"vehicleType\":\"EV\"", capturedRequests[0].Body);

        // 409 Conflict (already processed idempotently) -> Success
        var r2 = await target.SendAsync(msg);
        Assert.True(r2.IsSuccess);

        // 503 Service Unavailable -> Retryable failure
        var r3 = await target.SendAsync(msg);
        Assert.False(r3.IsSuccess);
        Assert.True(r3.IsRetryable);

        // 400 Bad Request -> Non-retryable (DeadLetter)
        var r4 = await target.SendAsync(msg);
        Assert.False(r4.IsSuccess);
        Assert.False(r4.IsRetryable);

        // VehicleDenied is skipped without calling ParkMesh
        var deniedMsg = msg with { EventType = "VehicleDenied" };
        var r5 = await target.SendAsync(deniedMsg);
        Assert.True(r5.IsSuccess);
        Assert.Equal(4, capturedRequests.Count);
    }

    private WebApplicationFactory<Program> CreateFactory(string? apiKey = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DatabasePath"] = _dbPath,
                    ["Storage:SeedDemoPolicies"] = "true",
                    ["Sync:PollIntervalMs"] = "100",
                    ["Security:ApiKey"] = apiKey ?? string.Empty
                });
            });
        });

    private sealed class MockHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public MockHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) =>
            _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _handler(request, cancellationToken);
    }
}
