using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Domain.Policies;

namespace GateSight.Edge.Api.Services;

public sealed record EdgeBootstrapOptions
{
    public bool SeedDemoPolicies { get; init; } = true;
}

public sealed class EdgeReadinessState
{
    private int _isReady;

    public bool IsReady => Volatile.Read(ref _isReady) == 1;
    public void MarkReady() => Volatile.Write(ref _isReady, 1);
}

public sealed class EdgeBootstrapHostedService : IHostedService
{
    private readonly IEdgeStorage _storage;
    private readonly IPolicyCache _policyCache;
    private readonly IAnprEngine _anprEngine;
    private readonly PipelineMetrics _metrics;
    private readonly EdgeBootstrapOptions _options;
    private readonly EdgeReadinessState _readinessState;
    private readonly ILogger<EdgeBootstrapHostedService> _logger;

    public EdgeBootstrapHostedService(
        IEdgeStorage storage,
        IPolicyCache policyCache,
        IAnprEngine anprEngine,
        PipelineMetrics metrics,
        EdgeBootstrapOptions options,
        EdgeReadinessState readinessState,
        ILogger<EdgeBootstrapHostedService> logger)
    {
        _storage = storage;
        _policyCache = policyCache;
        _anprEngine = anprEngine;
        _metrics = metrics;
        _options = options;
        _readinessState = readinessState;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _storage.InitializeAsync(cancellationToken).ConfigureAwait(false);

        var policies = await _storage.LoadPoliciesAsync(cancellationToken).ConfigureAwait(false);
        if (policies.Count == 0 && _options.SeedDemoPolicies)
        {
            var now = DateTimeOffset.UtcNow;
            PlatePolicy[] defaults =
            [
                new("ABC1D23", AccessRule.Authorized, VehicleType.EV, "Subscriber #104", UpdatedAtUtc: now),
                new("VIP9Z99", AccessRule.Vip, VehicleType.SUV, "Executive VIP", UpdatedAtUtc: now),
                new("MRK4E12", AccessRule.Authorized, VehicleType.Standard, "Fleet Unit #12", UpdatedAtUtc: now),
                new("BRA2E19", AccessRule.Authorized, VehicleType.PCD, "Priority Access", UpdatedAtUtc: now),
                new("OLD1234", AccessRule.Authorized, VehicleType.Moto, "Legacy Plate Courier", UpdatedAtUtc: now),
                new("BAD0X99", AccessRule.Blacklisted, VehicleType.Standard, "Security Alert", UpdatedAtUtc: now)
            ];

            foreach (var policy in defaults)
            {
                await _storage.UpsertPolicyAsync(policy, cancellationToken).ConfigureAwait(false);
            }

            policies = await _storage.LoadPoliciesAsync(cancellationToken).ConfigureAwait(false);
        }

        _policyCache.ReplaceAll(policies);

        var outboxCounts = await _storage.GetOutboxCountsAsync(cancellationToken).ConfigureAwait(false);
        _metrics.UpdatePendingOutbox(outboxCounts.Pending);

        await _anprEngine.WarmupAsync(cancellationToken).ConfigureAwait(false);
        _readinessState.MarkReady();

        _logger.LogInformation(
            "GateSight edge node ready (Provider={Provider}, Policies={PolicyCount}, PendingOutbox={Pending}).",
            _anprEngine.ProviderName,
            _policyCache.Count,
            outboxCounts.Pending);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
