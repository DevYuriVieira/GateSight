using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GateSight.IntegrationTests.NonFunctional;

[Trait("TestLevel", "System")]
[Trait("TestType", "NonFunctional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class NonFunctionalQualityTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public NonFunctionalQualityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-nfr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "nfr.db");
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
    public async Task PerformanceSla_EndToEndEdgeLatencyP95_StaysBelow50Milliseconds()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Warm-up iterations so Tier-1 JIT and SQLite page cache stabilize before SLA measurement
        for (var w = 0; w < 3; w++)
        {
            await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
            {
                gateId = $"GATE-WARM-{w}",
                plate = $"WRM{w}A1{w}",
                frameCount = 3,
                includeImageDataUrl = false
            });
        }

        var latencies = new List<double>(25);
        for (var i = 0; i < 25; i++)
        {
            var plate = $"NFR{i / 10:D1}{(char)('A' + (i % 26))}{i % 100:D2}";
            var res = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
            {
                gateId = "GATE-SLA",
                plate,
                frameCount = 3,
                includeImageDataUrl = false
            });
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);

            var json = await res.Content.ReadFromJsonAsync<JsonElement>();
            latencies.Add(json.GetProperty("stageTimingsMs").GetProperty("total").GetDouble());
        }

        latencies.Sort();
        var p95Index = (int)Math.Ceiling(0.95 * latencies.Count) - 1;
        var p95Ms = latencies[Math.Clamp(p95Index, 0, latencies.Count - 1)];

        Assert.True(p95Ms < 50.0, $"Expected edge P95 latency < 50ms, measured {p95Ms:F3}ms.");
    }

    [Fact]
    public async Task ConcurrencyAndLoad_ParallelMixedApiWorkload_ProducesZeroServerErrorsOrSqliteBusy()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var tasks = new List<Task<HttpResponseMessage>>();

        for (var i = 0; i < 12; i++)
        {
            var idx = i;
            tasks.Add(client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
            {
                gateId = $"GATE-C{idx % 3}",
                plate = $"CON{idx / 10:D1}{(char)('A' + idx)}{idx:D2}",
                frameCount = 3,
                includeImageDataUrl = false
            }));
            tasks.Add(client.GetAsync("/api/gate/state"));
            tasks.Add(client.GetAsync("/api/policies"));
            tasks.Add(client.GetAsync("/metrics"));
            tasks.Add(client.PutAsJsonAsync($"/api/policies/DYN{idx / 10:D1}A{idx:D2}", new
            {
                accessRule = idx % 2 == 0 ? "Authorized" : "Vip",
                vehicleType = "EV"
            }));
        }

        var responses = await Task.WhenAll(tasks);

        foreach (var response in responses)
        {
            Assert.True(
                (int)response.StatusCode < 500,
                $"Concurrent request failed with HTTP {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }

    [Fact]
    public void BackpressureMemoryBound_HighRateCameraFlood_CapsQueueAndTracksAllDrops()
    {
        var channel = new FrameIngestionChannel(capacity: 16);
        var now = DateTimeOffset.UtcNow;

        for (var i = 0; i < 1_000; i++)
        {
            channel.TryEnqueue(new FrameEnvelope("GATE-FLOOD", [], 1, 1, now.AddMilliseconds(i), FrameIndex: i));
        }

        Assert.Equal(984, channel.DroppedBackpressureCount);
        Assert.Equal(16, channel.Reader.Count);
    }

    [Fact]
    public async Task SecurityAndInputHardening_EnforcesApiKeyAndNeutralizesSqlInjectionAttempts()
    {
        using var factory = CreateFactory(apiKey: "prod-edge-key-99");
        using var client = factory.CreateClient();

        // All protected admin/sync endpoints must reject unauthenticated requests with RFC 9457 401
        HttpResponseMessage[] unauthorizedResponses =
        [
            await client.PutAsJsonAsync("/api/policies/NEW1A23", new { accessRule = "Authorized" }),
            await client.DeleteAsync("/api/policies/ABC1D23"),
            await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = true }),
            await client.PostAsync("/api/sync/drain", null),
            await client.PostAsync("/api/sync/dead-letter/replay", null)
        ];

        foreach (var res in unauthorizedResponses)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            Assert.Equal("application/problem+json", res.Content.Headers.ContentType?.MediaType);
        }

        // SQL injection attempt in plate parameter is rejected safely with 400 and never alters plate_policies
        using var sqliReq = new HttpRequestMessage(HttpMethod.Put, "/api/policies/'; DROP TABLE plate_policies; --")
        {
            Content = JsonContent.Create(new { accessRule = "Authorized" })
        };
        sqliReq.Headers.Add("X-Api-Key", "prod-edge-key-99");
        var sqliRes = await client.SendAsync(sqliReq);
        Assert.Equal(HttpStatusCode.BadRequest, sqliRes.StatusCode);

        var policiesAfter = await client.GetFromJsonAsync<JsonElement>("/api/policies");
        Assert.True(policiesAfter.GetProperty("count").GetInt32() >= 6);
    }

    [Fact]
    public async Task ObservabilityCompliance_ExposesValidOpenApiAndPrometheusExpositionFormat()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var openApiRes = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, openApiRes.StatusCode);
        var openApiJson = await openApiRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(openApiJson.TryGetProperty("paths", out var paths));
        Assert.True(paths.TryGetProperty("/api/gate/simulate/vehicle", out _));
        Assert.True(paths.TryGetProperty("/api/policies/{plate}", out _));

        // Generate a sample decision so Prometheus histograms/counters emit series
        await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-OBS",
            plate = "ABC1D23",
            frameCount = 3,
            includeImageDataUrl = false
        });

        var metricsRes = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, metricsRes.StatusCode);
        var body = await metricsRes.Content.ReadAsStringAsync();
        Assert.Contains("# TYPE gatesight_decisions_total counter", body);
        Assert.Contains("# TYPE gatesight_outbox_pending gauge", body);
        Assert.Contains("gatesight_pipeline_total_duration_ms", body);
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
}
