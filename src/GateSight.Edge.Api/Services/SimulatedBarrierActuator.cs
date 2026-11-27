using GateSight.Application.Abstractions;
using GateSight.Domain.Decisions;

namespace GateSight.Edge.Api.Services;

public sealed record BarrierSnapshot(
    BarrierState State,
    string? LastPlate,
    DecisionOutcome? LastOutcome,
    DateTimeOffset? LastUpdatedUtc);

public sealed class SimulatedBarrierActuator : IBarrierActuator
{
    private readonly Lock _lock = new();
    private BarrierState _state = BarrierState.Closed;
    private string? _lastPlate;
    private DecisionOutcome? _lastOutcome;
    private DateTimeOffset? _lastUpdatedUtc;

    public ValueTask ActuateAsync(GateDecision decision, CancellationToken cancellationToken = default)
    {
        UpdateState(decision);
        return ValueTask.CompletedTask;
    }

    public void UpdateState(GateDecision decision)
    {
        lock (_lock)
        {
            _state = decision.BarrierState;
            _lastPlate = decision.Plate;
            _lastOutcome = decision.Outcome;
            _lastUpdatedUtc = decision.DecidedAtUtc;
        }
    }

    public BarrierSnapshot GetSnapshot()
    {
        lock (_lock)
        {
            return new BarrierSnapshot(_state, _lastPlate, _lastOutcome, _lastUpdatedUtc);
        }
    }
}
