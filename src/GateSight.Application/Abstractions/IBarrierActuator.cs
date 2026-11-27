using GateSight.Domain.Decisions;

namespace GateSight.Application.Abstractions;

public interface IBarrierActuator
{
    ValueTask ActuateAsync(GateDecision decision, CancellationToken cancellationToken = default);
}
