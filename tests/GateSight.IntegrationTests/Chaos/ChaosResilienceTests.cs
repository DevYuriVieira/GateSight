using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace GateSight.IntegrationTests.Chaos;

[Trait("TestLevel", "System")]
[Trait("TestType", "NonFunctional")]
[Trait("TestTechnique", "BlackBox")]
public sealed class ChaosResilienceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public ChaosResilienceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"gatesight-chaos-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "chaos.db");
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
    public async Task CHAOS01_NetworkFlappingUnderConcurrentMultiGateTrafficAndPolicySwaps_PreservesZeroLossAndDrainsCleanly()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:DatabasePath"] = _dbPath,
                    ["Storage:SeedDemoPolicies"] = "true",
                    ["Gate:Mode"] = "OpenVisitorAllowed",
                    ["Sync:PollIntervalMs"] = "40"
                });
            });
        });

        using var client = factory.CreateClient();
        const int totalVehicles = 20;

        // Task 1: Flap network connectivity repeatedly while vehicles arrive
        var chaosFlapper = Task.Run(async () =>
        {
            for (var i = 0; i < 6; i++)
            {
                var res = await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = i % 2 == 0 });
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                await Task.Delay(35);
            }
        });

        // Task 2: Mutate L1 policies concurrently via PUT /api/policies/{plate}
        var policyMutator = Task.Run(async () =>
        {
            for (var i = 0; i < 10; i++)
            {
                var res = await client.PutAsJsonAsync($"/api/policies/CHS{i / 10:D1}A{i:D2}", new
                {
                    accessRule = "Authorized",
                    vehicleType = "EV",
                    ownerLabel = $"Chaos #{i}"
                });
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            }
        });

        // Task 3: Drive 4 parallel gate lanes, each processing 5 sequential vehicles (20 total)
        var laneTasks = Enumerable.Range(0, 4).Select(async lane =>
        {
            var gateId = $"GATE-CH{lane}";
            for (var seq = 0; seq < 5; seq++)
            {
                var idx = (lane * 5) + seq;
                var plate = $"FLG{idx / 10:D1}{(char)('A' + (idx % 26))}{idx % 100:D2}";
                var res = await client.PostAsJsonAsync("/api/gate/simulate/vehicle", new
                {
                    gateId,
                    plate,
                    frameCount = 3,
                    includeImageDataUrl = false
                });
                Assert.Equal(HttpStatusCode.OK, res.StatusCode);
                var json = await res.Content.ReadFromJsonAsync<JsonElement>();
                Assert.Equal("Allow", json.GetProperty("decision").GetString());
            }
        }).ToArray();

        await Task.WhenAll([chaosFlapper, policyMutator, .. laneTasks]);

        // Stabilize network online and verify every single passage drains from SQLite WAL with zero dead-letters
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/sync/network-mode", new { offline = false })).StatusCode);

        var deadline = DateTimeOffset.UtcNow.AddSeconds(6);
        JsonElement outbox = default;
        var drained = false;
        while (DateTimeOffset.UtcNow < deadline)
        {
            outbox = await client.GetFromJsonAsync<JsonElement>("/api/sync/outbox");
            if (outbox.GetProperty("pending").GetInt32() == 0 &&
                outbox.GetProperty("sent").GetInt32() == totalVehicles)
            {
                drained = true;
                break;
            }

            await Task.Delay(50);
        }

        Assert.True(drained, $"Expected all {totalVehicles} outbox events drained after network stabilization. Last outbox: {outbox}");
        Assert.Equal(0, outbox.GetProperty("deadLetter").GetInt32());

        var passages = await client.GetFromJsonAsync<JsonElement>("/api/gate/passages?limit=50");
        Assert.Equal(totalVehicles, passages.GetProperty("count").GetInt32());
    }
}
