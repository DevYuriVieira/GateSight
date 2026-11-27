using GateSight.Domain.Plates;
using GateSight.Domain.Policies;

namespace GateSight.Domain.Decisions;

public sealed record GateDecisionOptions
{
    public GateMode Mode { get; init; } = GateMode.StrictWhitelistOnly;
}

public sealed record GateDecision(
    Guid PassageId,
    string GateId,
    string Plate,
    PlateFormat PlateFormat,
    VehicleType VehicleType,
    DecisionOutcome Outcome,
    DecisionReason Reason,
    BarrierState BarrierState,
    bool ShouldOpenBarrier,
    bool ShouldPersistAudit,
    bool ShouldEnqueueOutbox,
    double Confidence,
    int VotesCount,
    DateTimeOffset DecidedAtUtc,
    TimeSpan? RemainingCooldown = null,
    string? OwnerLabel = null);
