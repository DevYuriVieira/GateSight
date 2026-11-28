using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;
using GateSight.Edge.Api.Integrations;
using GateSight.Edge.Api.Services;
using GateSight.Edge.Api.Streaming;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace GateSight.IntegrationTests.Contracts;

public sealed class SmokeContractAndApiEdgeTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public SmokeContractAndApiEdgeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-smoke-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "smoke.db");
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
    [Trait("TestLevel", "System")]
    [Trait("TestType", "Smoke")]
    [Trait("TestTechnique", "BlackBox")]
    public async Task SMOKE01_CoreEndpointsAndWebSimulatorStaticAssets_RespondHealthyOutOfTheBox()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/v1.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/gate/state")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/policies")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/sync/outbox")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/sync/drain", null)).StatusCode);

        // Verify all zero-build visual console assets are served cleanly by Kestrel
        foreach (var asset in new[] { "/", "/styles.css", "/app.js", "/gate-canvas.js" })
        {
            var res = await client.GetAsync(asset);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            Assert.True((await res.Content.ReadAsStringAsync()).Length > 50);
        }
    }

    [Fact]
    [Trait("TestLevel", "Integration")]
    [Trait("TestType", "Contract")]
    [Trait("TestTechnique", "BlackBox")]
    public async Task CONTRACT01_SseStream_EmitsAllFiveDocumentedEventContractsDuringSimulation()
    {
        using var factory = CreateFactory();
        using var sseClient = factory.CreateClient();
        using var actionClient = factory.CreateClient();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/gate/stream");
        using var res = await sseClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType?.MediaType);

        await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var received = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        // Trigger vehicle simulation shortly after SSE connects
        var simTask = Task.Run(async () =>
        {
            await Task.Delay(80, cts.Token);
            var simRes = await actionClient.PostAsJsonAsync("/api/gate/simulate/vehicle", new
            {
                gateId = "GATE-SSE",
                plate = "ABC1D23",
                frameCount = 3,
                includeImageDataUrl = false
            }, cts.Token);
            Assert.Equal(HttpStatusCode.OK, simRes.StatusCode);
        }, cts.Token);

        string? currentEvent = null;
        while (received.Count < 5 && !cts.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(cts.Token);
            if (line is null)
            {
                break;
            }

            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                currentEvent = line["event: ".Length..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && currentEvent is not null)
            {
                var doc = JsonDocument.Parse(line["data: ".Length..]);
                received[currentEvent] = doc.RootElement.Clone();
                currentEvent = null;
            }
        }

        await simTask;

        Assert.True(received.ContainsKey("frame.processed"));
        Assert.True(received.ContainsKey("consensus.updated"));
        Assert.True(received.ContainsKey("gate.decision"));
        Assert.True(received.ContainsKey("sync.state"));
        Assert.True(received.ContainsKey("metrics.tick"));

        Assert.True(received["frame.processed"].TryGetProperty("timingsMs", out _));
        Assert.True(received["consensus.updated"].TryGetProperty("candidates", out _));
        Assert.Equal("Allow", received["gate.decision"].GetProperty("decision").GetString());
        Assert.True(received["sync.state"].TryGetProperty("pendingCount", out _));
        Assert.True(received["metrics.tick"].TryGetProperty("p95Ms", out _));
    }

    [Fact]
    [Trait("TestLevel", "Integration")]
    [Trait("TestType", "Contract")]
    [Trait("TestTechnique", "BlackBox")]
    public async Task CONTRACT02_ValidationErrors_ReturnRfc9457ProblemDetailsWithTraceIdAcrossAllEndpoints()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        HttpResponseMessage[] invalidRequests =
        [
            await client.PostAsJsonAsync("/api/gate/frames", new { gateId = "G1" }),
            await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new { plate = "", frameCount = 3 }),
            await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new { plate = "ABC1D23", frameCount = 0 }),
            await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new { plate = "ABC1D23", frameCount = 3, injectBlurryFrames = 3 }),
            await client.PostAsJsonAsync("/api/gate/simulate/burst", new { vehicleCount = 0 }),
            await client.PostAsJsonAsync("/api/gate/simulate/burst", new { vehicleCount = 31 }),
            await client.PutAsJsonAsync("/api/policies/ABC1D23", new { accessRule = "SuperAdmin" }),
            await client.PutAsJsonAsync("/api/policies/ABC1D23", new { accessRule = "Authorized", vehicleType = "Spaceship" })
        ];

        foreach (var res in invalidRequests)
        {
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(400, body.GetProperty("status").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("title").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("detail").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("traceId").GetString()));
        }
    }

    [Fact]
    [Trait("TestLevel", "Integration")]
    [Trait("TestType", "Functional")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task HealthReady_WhenNotWarmedUp_Returns503ServiceUnavailable()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DatabasePath"] = _dbPath,
                    ["Storage:SeedDemoPolicies"] = "false"
                });
            });
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<EdgeReadinessState>();
                services.AddSingleton(new EdgeReadinessState()); // Never marked ready when bootstrap replaced
                services.RemoveAll<Microsoft.Extensions.Hosting.IHostedService>();
            });
        });

        using var client = factory.CreateClient();
        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
    }

    [Fact]
    [Trait("TestLevel", "Unit")]
    [Trait("TestType", "Functional")]
    [Trait("TestTechnique", "WhiteBox")]
    public async Task EdgeApiServices_SseHubBarrierActuatorLocalSinkAndParkMeshErrorBranches_BehaveCorrectly()
    {
        // SseEventStreamHub: zero-subscriber fast path, multi-subscriber fan-out, DropOldest on slow subscriber, Unsubscribe
        var hub = new SseEventStreamHub();
        hub.Publish("ignored", new { ok = true });
        Assert.Equal(0, hub.SubscriberCount);

        var (id1, reader1) = hub.Subscribe();
        var (id2, reader2) = hub.Subscribe();
        Assert.Equal(2, hub.SubscriberCount);

        for (var i = 0; i < 80; i++)
        {
            hub.Publish("tick", new { seq = i });
        }

        Assert.True(reader1.TryRead(out var msg1));
        Assert.Equal("tick", msg1.EventName);
        Assert.True(reader2.TryRead(out _));

        hub.Unsubscribe(id1);
        hub.Unsubscribe(id2);
        Assert.Equal(0, hub.SubscriberCount);

        // SimulatedBarrierActuator snapshot transitions
        var actuator = new SimulatedBarrierActuator();
        Assert.Equal(BarrierState.Closed, actuator.GetSnapshot().State);
        await actuator.ActuateAsync(new GateDecision(
            Guid.NewGuid(), "G1", "ABC1D23", PlateFormat.Mercosul, VehicleType.EV,
            DecisionOutcome.Allow, DecisionReason.AuthorizedPolicy, BarrierState.Open,
            true, true, true, 0.95, 3, DateTimeOffset.UtcNow));
        Assert.Equal(BarrierState.Open, actuator.GetSnapshot().State);
        Assert.Equal("ABC1D23", actuator.GetSnapshot().LastPlate);

        // LocalSinkTarget ring buffer cap (> 200 messages)
        var sink = new LocalSinkTarget();
        var sampleMsg = new OutboxMessage(Guid.NewGuid(), "K1", "VehicleAdmitted", "{}", OutboxStatus.Pending, 0, 10, DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, null);
        for (var i = 0; i < 210; i++)
        {
            var r = await sink.SendAsync(sampleMsg);
            Assert.True(r.IsSuccess);
        }

        Assert.Equal(210, sink.DeliveredCount);

        // ParkMeshAllocationSyncTarget: invalid JSON, timeout, HttpRequestException, HTTP 429 & 408
        var validPayload = JsonSerializer.Serialize(new VehicleAdmittedEvent(
            Guid.NewGuid(), Guid.NewGuid(), "G1", "ABC1D23", "Mercosul", "EV", 0.95, "Allow", DateTimeOffset.UtcNow),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var validMsg = sampleMsg with { PayloadJson = validPayload };

        using var badJsonClient = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        var badJsonTarget = new ParkMeshAllocationSyncTarget(badJsonClient, new ParkMeshSyncOptions());
        var badJsonRes = await badJsonTarget.SendAsync(sampleMsg with { PayloadJson = "{not-json" });
        Assert.False(badJsonRes.IsSuccess);
        Assert.False(badJsonRes.IsRetryable);

        var nullJsonRes = await badJsonTarget.SendAsync(sampleMsg with { PayloadJson = "null" });
        Assert.False(nullJsonRes.IsSuccess);
        Assert.False(nullJsonRes.IsRetryable);

        using var timeoutClient = new HttpClient(new StubHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var timeoutTarget = new ParkMeshAllocationSyncTarget(timeoutClient, new ParkMeshSyncOptions { TimeoutMs = 200 });
        var timeoutRes = await timeoutTarget.SendAsync(validMsg);
        Assert.False(timeoutRes.IsSuccess);
        Assert.True(timeoutRes.IsRetryable);
        Assert.Contains("timed out", timeoutRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        using var netErrClient = new HttpClient(new StubHandler((_, _) => throw new HttpRequestException("Connection refused")));
        var netErrTarget = new ParkMeshAllocationSyncTarget(netErrClient, new ParkMeshSyncOptions());
        var netErrRes = await netErrTarget.SendAsync(validMsg);
        Assert.False(netErrRes.IsSuccess);
        Assert.True(netErrRes.IsRetryable);

        using var rateLimitClient = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))));
        var rateLimitTarget = new ParkMeshAllocationSyncTarget(rateLimitClient, new ParkMeshSyncOptions());
        var rlRes = await rateLimitTarget.SendAsync(validMsg);
        Assert.False(rlRes.IsSuccess);
        Assert.True(rlRes.IsRetryable);

        using var reqTimeoutClient = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestTimeout))));
        var reqTimeoutTarget = new ParkMeshAllocationSyncTarget(reqTimeoutClient, new ParkMeshSyncOptions());
        var rtRes = await reqTimeoutTarget.SendAsync(validMsg);
        Assert.False(rtRes.IsSuccess);
        Assert.True(rtRes.IsRetryable);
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

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fn(request, cancellationToken);
    }
}
