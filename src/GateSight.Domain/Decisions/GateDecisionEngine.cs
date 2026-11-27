using System.Collections.Concurrent;
using GateSight.Domain.Consensus;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;

namespace GateSight.Domain.Decisions;

/// <summary>
/// Pure in-memory edge decision engine combining anti-passback protection and lock-free L1 policy lookup.
/// Never performs network or disk I/O.
/// </summary>
public sealed class GateDecisionEngine
{
    private readonly IPolicyLookup _policyLookup;
    private readonly AntiPassbackGuard _antiPassbackGuard;
    private readonly GateDecisionOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, Lock> _gateLocks = new(StringComparer.OrdinalIgnoreCase);

    public GateDecisionEngine(
        IPolicyLookup policyLookup,
        AntiPassbackGuard antiPassbackGuard,
        GateDecisionOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _policyLookup = policyLookup ?? throw new ArgumentNullException(nameof(policyLookup));
        _antiPassbackGuard = antiPassbackGuard ?? throw new ArgumentNullException(nameof(antiPassbackGuard));
        _options = options ?? new GateDecisionOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public GateDecision Evaluate(ConsensusResult consensusResult)
    {
        ArgumentNullException.ThrowIfNull(consensusResult);

        if (!consensusResult.IsReached || string.IsNullOrWhiteSpace(consensusResult.WinningPlate))
        {
            var now = _timeProvider.GetUtcNow();
            return new GateDecision(
                PassageId: Guid.Empty,
                GateId: consensusResult.GateId,
                Plate: string.Empty,
                PlateFormat: PlateFormat.Unknown,
                VehicleType: VehicleType.Standard,
                Outcome: DecisionOutcome.LowConfidenceHold,
                Reason: DecisionReason.LowConfidence,
                BarrierState: BarrierState.Closed,
                ShouldOpenBarrier: false,
                ShouldPersistAudit: false,
                ShouldEnqueueOutbox: false,
                Confidence: consensusResult.ConsolidatedConfidence,
                VotesCount: consensusResult.VotesCount,
                DecidedAtUtc: now);
        }

        return Evaluate(
            consensusResult.GateId,
            consensusResult.WinningPlate,
            consensusResult.PlateFormat,
            consensusResult.ConsolidatedConfidence,
            consensusResult.VotesCount);
    }

    public GateDecision Evaluate(
        string gateId,
        string normalizedPlate,
        PlateFormat plateFormat,
        double confidence,
        int votesCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedPlate);

        var gateLock = _gateLocks.GetOrAdd(gateId, static _ => new Lock());

        lock (gateLock)
        {
            var now = _timeProvider.GetUtcNow();

            // 1. Anti-passback guard (same gate + plate within cooldown window)
            if (_antiPassbackGuard.IsInCooldown(gateId, normalizedPlate, out var remainingCooldown))
            {
                return new GateDecision(
                    PassageId: Guid.Empty,
                    GateId: gateId,
                    Plate: normalizedPlate,
                    PlateFormat: plateFormat,
                    VehicleType: VehicleType.Standard,
                    Outcome: DecisionOutcome.DebounceIgnored,
                    Reason: DecisionReason.AntiPassbackCooldown,
                    BarrierState: BarrierState.Open,
                    ShouldOpenBarrier: false,
                    ShouldPersistAudit: false,
                    ShouldEnqueueOutbox: false,
                    Confidence: confidence,
                    VotesCount: votesCount,
                    DecidedAtUtc: now,
                    RemainingCooldown: remainingCooldown);
            }

            var passageId = Guid.CreateVersion7(now);

            // 2. Lock-free L1 policy lookup
            if (_policyLookup.TryGetPolicy(normalizedPlate, out var policy))
            {
                if (!policy.IsExpiredAt(now))
                {
                    return policy.AccessRule switch
                    {
                        AccessRule.Blacklisted => new GateDecision(
                            PassageId: passageId,
                            GateId: gateId,
                            Plate: normalizedPlate,
                            PlateFormat: plateFormat,
                            VehicleType: policy.VehicleType,
                            Outcome: DecisionOutcome.DenyBlacklisted,
                            Reason: DecisionReason.BlacklistedPolicy,
                            BarrierState: BarrierState.Denied,
                            ShouldOpenBarrier: false,
                            ShouldPersistAudit: true,
                            ShouldEnqueueOutbox: true,
                            Confidence: confidence,
                            VotesCount: votesCount,
                            DecidedAtUtc: now,
                            OwnerLabel: policy.OwnerLabel),

                        AccessRule.Vip => AllowAndRecordCooldown(
                            passageId,
                            gateId,
                            normalizedPlate,
                            plateFormat,
                            policy.VehicleType,
                            DecisionReason.VipPolicy,
                            confidence,
                            votesCount,
                            now,
                            policy.OwnerLabel),

                        _ => AllowAndRecordCooldown(
                            passageId,
                            gateId,
                            normalizedPlate,
                            plateFormat,
                            policy.VehicleType,
                            DecisionReason.AuthorizedPolicy,
                            confidence,
                            votesCount,
                            now,
                            policy.OwnerLabel)
                    };
                }

                // Policy exists but has expired
                return EvaluateUnknownOrExpired(
                    passageId,
                    gateId,
                    normalizedPlate,
                    plateFormat,
                    policy.VehicleType,
                    DecisionReason.PolicyExpired,
                    confidence,
                    votesCount,
                    now,
                    policy.OwnerLabel);
            }

            // 3. Plate not found in L1 cache
            return EvaluateUnknownOrExpired(
                passageId,
                gateId,
                normalizedPlate,
                plateFormat,
                VehicleType.Standard,
                DecisionReason.UnknownPlateStrictMode,
                confidence,
                votesCount,
                now,
                ownerLabel: null);
        }
    }

    private GateDecision EvaluateUnknownOrExpired(
        Guid passageId,
        string gateId,
        string normalizedPlate,
        PlateFormat plateFormat,
        VehicleType vehicleType,
        DecisionReason strictDenyReason,
        double confidence,
        int votesCount,
        DateTimeOffset now,
        string? ownerLabel)
    {
        if (_options.Mode == GateMode.OpenVisitorAllowed)
        {
            return AllowAndRecordCooldown(
                passageId,
                gateId,
                normalizedPlate,
                plateFormat,
                vehicleType,
                DecisionReason.OpenVisitorMode,
                confidence,
                votesCount,
                now,
                ownerLabel);
        }

        return new GateDecision(
            PassageId: passageId,
            GateId: gateId,
            Plate: normalizedPlate,
            PlateFormat: plateFormat,
            VehicleType: vehicleType,
            Outcome: DecisionOutcome.DenyUnknown,
            Reason: strictDenyReason,
            BarrierState: BarrierState.Denied,
            ShouldOpenBarrier: false,
            ShouldPersistAudit: true,
            ShouldEnqueueOutbox: true,
            Confidence: confidence,
            VotesCount: votesCount,
            DecidedAtUtc: now,
            OwnerLabel: ownerLabel);
    }

    private GateDecision AllowAndRecordCooldown(
        Guid passageId,
        string gateId,
        string normalizedPlate,
        PlateFormat plateFormat,
        VehicleType vehicleType,
        DecisionReason reason,
        double confidence,
        int votesCount,
        DateTimeOffset now,
        string? ownerLabel)
    {
        _antiPassbackGuard.Record(gateId, normalizedPlate);

        return new GateDecision(
            PassageId: passageId,
            GateId: gateId,
            Plate: normalizedPlate,
            PlateFormat: plateFormat,
            VehicleType: vehicleType,
            Outcome: DecisionOutcome.Allow,
            Reason: reason,
            BarrierState: BarrierState.Open,
            ShouldOpenBarrier: true,
            ShouldPersistAudit: true,
            ShouldEnqueueOutbox: true,
            Confidence: confidence,
            VotesCount: votesCount,
            DecidedAtUtc: now,
            OwnerLabel: ownerLabel);
    }
}
