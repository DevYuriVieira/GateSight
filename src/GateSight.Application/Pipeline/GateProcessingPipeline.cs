using System.Diagnostics;
using System.Text.Json;
using GateSight.Application.Abstractions;
using GateSight.Application.Sync;
using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Plates;

namespace GateSight.Application.Pipeline;

public sealed record FrameProcessingOutcome(
    string GateId,
    int FrameIndex,
    AnprInferenceResult Inference,
    PlateNormalizationResult Normalization,
    ConsensusResult Consensus,
    GateDecision? Decision,
    StageTimings StageTimings,
    bool OfflineMode,
    Guid? OutboxEventId,
    string? ImageDataUrl = null);

public sealed class GateProcessingPipeline
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IAnprEngine _anprEngine;
    private readonly MultiFrameConsensusAggregator _consensusAggregator;
    private readonly GateDecisionEngine _decisionEngine;
    private readonly IEdgeStorage _edgeStorage;
    private readonly IBarrierActuator? _barrierActuator;
    private readonly NetworkFaultToggle _networkFaultToggle;
    private readonly OutboxSyncService? _outboxSyncService;
    private readonly TimeProvider _timeProvider;
    private readonly int _defaultMaxOutboxAttempts;
    private readonly bool _requireAuditBeforeOpen;

    public GateProcessingPipeline(
        IAnprEngine anprEngine,
        MultiFrameConsensusAggregator consensusAggregator,
        GateDecisionEngine decisionEngine,
        IEdgeStorage edgeStorage,
        NetworkFaultToggle networkFaultToggle,
        IBarrierActuator? barrierActuator = null,
        OutboxSyncService? outboxSyncService = null,
        TimeProvider? timeProvider = null,
        int defaultMaxOutboxAttempts = 10,
        bool requireAuditBeforeOpen = false)
    {
        _anprEngine = anprEngine ?? throw new ArgumentNullException(nameof(anprEngine));
        _consensusAggregator = consensusAggregator ?? throw new ArgumentNullException(nameof(consensusAggregator));
        _decisionEngine = decisionEngine ?? throw new ArgumentNullException(nameof(decisionEngine));
        _edgeStorage = edgeStorage ?? throw new ArgumentNullException(nameof(edgeStorage));
        _networkFaultToggle = networkFaultToggle ?? throw new ArgumentNullException(nameof(networkFaultToggle));
        _barrierActuator = barrierActuator;
        _outboxSyncService = outboxSyncService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _defaultMaxOutboxAttempts = defaultMaxOutboxAttempts;
        _requireAuditBeforeOpen = requireAuditBeforeOpen;
    }

    public async Task<FrameProcessingOutcome> ProcessFrameAsync(
        FrameEnvelope frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);

        using var activity = GateSightTelemetry.ActivitySource.StartActivity("gate.process_frame");
        activity?.SetTag("gate.id", frame.GateId);
        activity?.SetTag("anpr.provider", _anprEngine.ProviderName);

        var inference = await _anprEngine.ProcessFrameAsync(frame, cancellationToken).ConfigureAwait(false);

        var decisionStart = Stopwatch.GetTimestamp();

        var normalization = inference.PlateDetected
            ? MercosulPlateNormalizer.Normalize(inference.RawOcrText.AsSpan(), inference.RawConfidence)
            : PlateNormalizationResult.Invalid;

        var capturedAtUtc = frame.CapturedAtUtc == default ? _timeProvider.GetUtcNow() : frame.CapturedAtUtc;
        var observation = new FrameObservation(
            frame.GateId,
            normalization.NormalizedPlate,
            normalization.Format,
            normalization.AdjustedConfidence,
            inference.BoundingBox,
            capturedAtUtc,
            normalization.IsValid);

        var consensus = _consensusAggregator.Observe(in observation);
        GateDecision? decision = consensus.IsReached ? _decisionEngine.Evaluate(consensus) : null;

        var consensusAndDecisionMs = Stopwatch.GetElapsedTime(decisionStart).TotalMilliseconds;

        var offlineMode = _networkFaultToggle.IsOfflineSimulated;
        var sqliteCommitMs = 0.0;
        Guid? outboxEventId = null;

        if (decision is not null)
        {
            if (!_requireAuditBeforeOpen && decision.ShouldOpenBarrier && _barrierActuator is not null)
            {
                await _barrierActuator.ActuateAsync(decision, cancellationToken).ConfigureAwait(false);
            }

            if (decision.ShouldPersistAudit)
            {
                var commitStart = Stopwatch.GetTimestamp();
                var outboxMessage = decision.ShouldEnqueueOutbox
                    ? BuildOutboxMessage(decision, _defaultMaxOutboxAttempts)
                    : null;

                var preCommitTimings = new StageTimings(
                    inference.PreprocessMs,
                    inference.DetectMs,
                    inference.OcrMs,
                    consensusAndDecisionMs,
                    SqliteCommitMs: 0.0);

                var passage = new GatePassageRecord(
                    decision.PassageId,
                    decision.GateId,
                    decision.Plate,
                    decision.PlateFormat,
                    decision.VehicleType,
                    decision.Outcome,
                    decision.Confidence,
                    decision.VotesCount,
                    offlineMode,
                    preCommitTimings,
                    decision.DecidedAtUtc);

                await _edgeStorage.RecordPassageAndOutboxAsync(passage, outboxMessage, cancellationToken)
                    .ConfigureAwait(false);

                sqliteCommitMs = Stopwatch.GetElapsedTime(commitStart).TotalMilliseconds;
                outboxEventId = outboxMessage?.EventId;

                if (outboxMessage is not null && !offlineMode)
                {
                    _outboxSyncService?.NotifyPendingWork();
                }
            }

            if (_requireAuditBeforeOpen && decision.ShouldOpenBarrier && _barrierActuator is not null)
            {
                await _barrierActuator.ActuateAsync(decision, cancellationToken).ConfigureAwait(false);
            }
        }

        var finalTimings = new StageTimings(
            inference.PreprocessMs,
            inference.DetectMs,
            inference.OcrMs,
            consensusAndDecisionMs,
            sqliteCommitMs);

        if (activity is not null)
        {
            activity.SetTag("consensus.status", consensus.Status.ToString());
            activity.SetTag("offline.mode", offlineMode);
            activity.SetTag("pipeline.total_ms", Math.Round(finalTimings.TotalMs, 3));
            if (decision is not null)
            {
                activity.SetTag("decision.outcome", decision.Outcome.ToString());
                activity.SetTag("decision.plate", decision.Plate);
            }
        }

        return new FrameProcessingOutcome(
            frame.GateId,
            frame.FrameIndex,
            inference,
            normalization,
            consensus,
            decision,
            finalTimings,
            offlineMode,
            outboxEventId,
            frame.ImageDataUrl);
    }

    private static OutboxMessage BuildOutboxMessage(GateDecision decision, int maxAttempts)
    {
        var eventId = Guid.CreateVersion7(decision.DecidedAtUtc);
        var idempotencyKey = $"{decision.GateId}:{decision.PassageId:D}";

        string eventType;
        string payloadJson;

        if (decision.Outcome == DecisionOutcome.Allow)
        {
            eventType = "VehicleAdmitted";
            var payload = new VehicleAdmittedEvent(
                eventId,
                decision.PassageId,
                decision.GateId,
                decision.Plate,
                decision.PlateFormat.ToString(),
                decision.VehicleType.ToString(),
                decision.Confidence,
                decision.Outcome.ToString(),
                decision.DecidedAtUtc);
            payloadJson = JsonSerializer.Serialize(payload, SerializerOptions);
        }
        else
        {
            eventType = "VehicleDenied";
            var payload = new VehicleDeniedEvent(
                eventId,
                decision.PassageId,
                decision.GateId,
                decision.Plate,
                decision.PlateFormat.ToString(),
                decision.Outcome.ToString(),
                decision.Reason.ToString(),
                decision.Confidence,
                decision.DecidedAtUtc);
            payloadJson = JsonSerializer.Serialize(payload, SerializerOptions);
        }

        return new OutboxMessage(
            EventId: eventId,
            IdempotencyKey: idempotencyKey,
            EventType: eventType,
            PayloadJson: payloadJson,
            Status: OutboxStatus.Pending,
            AttemptCount: 0,
            MaxAttempts: maxAttempts,
            NextAttemptUtc: decision.DecidedAtUtc,
            LastError: null,
            CreatedAtUtc: decision.DecidedAtUtc,
            SentAtUtc: null);
    }
}
