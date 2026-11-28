using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GateSight.IntegrationTests.Acceptance;

[Trait("TestLevel", "Acceptance")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class AcceptanceScenarioTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public AcceptanceScenarioTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-uat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "uat.db");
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
    public async Task UAT01_AutonomousOfflineEntry_AdmitsSubscriberUnder50MsAndQueuesDurableAudit()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Given internet connectivity is lost
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = true })).StatusCode);

        // When an authorized subscriber arrives
        var response = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-N1",
            plate = "ABC1D23",
            frameCount = 3,
            includeImageDataUrl = false
        });

        // Then the barrier opens under 50ms and queues the passage durably in SQLite WAL
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Allow", json.GetProperty("decision").GetString());
        Assert.True(json.GetProperty("barrierOpened").GetBoolean());
        Assert.True(json.GetProperty("offlineQueued").GetBoolean());
        Assert.True(json.GetProperty("stageTimingsMs").GetProperty("total").GetDouble() < 50.0);
    }

    [Fact]
    public async Task UAT02_BlurryAndOcrConfusedFrames_DoNotWronglyBlockAuthorizedDriver()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Given a degraded camera burst with 1 blurry misread + 1 OCR confusion frame
        var response = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-N1",
            plate = "ABC1D23",
            frameCount = 4,
            injectBlurryFrames = 1,
            injectOcrConfusion = true,
            includeImageDataUrl = false
        });

        // Then Mercosul positional correction + multi-frame consensus admits the true plate
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("consensusReached").GetBoolean());
        Assert.Equal("ABC1D23", json.GetProperty("plate").GetString());
        Assert.Equal("Mercosul", json.GetProperty("plateFormat").GetString());
        Assert.Equal("Allow", json.GetProperty("decision").GetString());
        Assert.True(json.GetProperty("barrierOpened").GetBoolean());
    }

    [Fact]
    public async Task UAT03_BlacklistedVehicle_IsBlockedUntilOperatorOverridesPolicyInRealTime()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        // Given a blacklisted vehicle approaches the barrier
        var blocked = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-SEC",
            plate = "BAD0X99",
            frameCount = 3,
            includeImageDataUrl = false
        });
        var blockedJson = await blocked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DenyBlacklisted", blockedJson.GetProperty("decision").GetString());
        Assert.False(blockedJson.GetProperty("barrierOpened").GetBoolean());

        // When the operator clears the alert via PUT /api/policies/{plate}
        var overrideRes = await client.PutAsJsonAsync("/api/policies/BAD0X99", new
        {
            accessRule = "Authorized",
            vehicleType = "Standard",
            ownerLabel = "Operator Cleared"
        });
        Assert.Equal(HttpStatusCode.OK, overrideRes.StatusCode);

        // Then the vehicle is admitted immediately via lock-free L1 atomic swap
        var admitted = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-SEC",
            plate = "BAD0X99",
            frameCount = 3,
            includeImageDataUrl = false
        });
        var admittedJson = await admitted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Allow", admittedJson.GetProperty("decision").GetString());
        Assert.True(admittedJson.GetProperty("barrierOpened").GetBoolean());
    }

    [Fact]
    public async Task UAT04_AntiPassback_PreventsDuplicateOpeningsAndAuditFloodWhileVehicleStaysOnLoop()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var first = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-LOOP",
            plate = "VIP9Z99",
            frameCount = 3,
            includeImageDataUrl = false
        });
        Assert.Equal("Allow", (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("decision").GetString());

        var duplicate = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-LOOP",
            plate = "VIP9Z99",
            frameCount = 3,
            includeImageDataUrl = false
        });
        var dupJson = await duplicate.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DebounceIgnored", dupJson.GetProperty("decision").GetString());
        Assert.False(dupJson.GetProperty("barrierOpened").GetBoolean());

        var passages = await client.GetFromJsonAsync<JsonElement>("/api/gate/passages?limit=20");
        Assert.Equal(1, passages.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task UAT05_OpenVisitorLane_AdmitsUnknownVisitorsWhileStillBlockingBlacklistedVehicles()
    {
        using var factory = CreateFactory(gateMode: "OpenVisitorAllowed");
        using var client = factory.CreateClient();

        var visitor = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-VIS",
            plate = "VIS5T88",
            frameCount = 3,
            includeImageDataUrl = false
        });
        var visitorJson = await visitor.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Allow", visitorJson.GetProperty("decision").GetString());
        Assert.Equal("OpenVisitorMode", visitorJson.GetProperty("reason").GetString());

        var blacklisted = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
        {
            gateId = "GATE-VIS",
            plate = "BAD0X99",
            frameCount = 3,
            includeImageDataUrl = false
        });
        var blacklistedJson = await blacklisted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("DenyBlacklisted", blacklistedJson.GetProperty("decision").GetString());
        Assert.False(blacklistedJson.GetProperty("barrierOpened").GetBoolean());
    }

    private WebApplicationFactory<Program> CreateFactory(string gateMode = "StrictWhitelistOnly") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DatabasePath"] = _dbPath,
                    ["Storage:SeedDemoPolicies"] = "true",
                    ["Gate:Mode"] = gateMode,
                    ["Sync:PollIntervalMs"] = "100"
                });
            });
        });
}
