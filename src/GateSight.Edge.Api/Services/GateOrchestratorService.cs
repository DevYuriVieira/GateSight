using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Edge.Api.Streaming;
using GateSight.Inference.Synthetic;

namespace GateSight.Edge.Api.Services;

public sealed class GateOrchestratorService
{
    private readonly GateProcessingPipeline _pipeline;
    private readonly SyntheticPlateFrameGenerator _frameGenerator;
    private readonly SimulatedBarrierActuator _barrierActuator;
    private readonly IEdgeStorage _storage;
    private readonly NetworkFaultToggle _networkFaultToggle;
    private readonly OutboxSyncService _outboxSyncService;
    private readonly PipelineMetrics _metrics;
    private readonly SseEventStreamHub _sseHub;
    private readonly TimeProvider _timeProvider;

    public GateOrchestratorService(
        GateProcessingPipeline pipeline,
        SyntheticPlateFrameGenerator frameGenerator,
        SimulatedBarrierActuator barrierActuator,
        IEdgeStorage storage,
        NetworkFaultToggle networkFaultToggle,
        OutboxSyncService outboxSyncService,
        PipelineMetrics metrics,
        SseEventStreamHub sseHub,
        TimeProvider timeProvider)
    {
        _pipeline = pipeline;
        _frameGenerator = frameGenerator;
        _barrierActuator = barrierActuator;
        _storage = storage;
        _networkFaultToggle = networkFaultToggle;
        _outboxSyncService = outboxSyncService;
        _metrics = metrics;
        _sseHub = sseHub;
        _timeProvider = timeProvider;
    }

    public async Task<FrameProcessingOutcome> ProcessSingleFrameAsync(
        FrameEnvelope frame,
        CancellationToken cancellationToken = default)
    {
        var outcome = await _pipeline.ProcessFrameAsync(frame, cancellationToken).ConfigureAwait(false);
        await PublishTelemetryAndSideEffectsAsync(outcome, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    public async Task<IReadOnlyList<FrameProcessingOutcome>> SimulateVehicleAsync(
        string gateId,
        string plate,
        int frameCount,
        int injectBlurryFrames,
        bool injectOcrConfusion,
        bool includeImageDataUrl,
        CancellationToken cancellationToken = default)
    {
        var startUtc = _timeProvider.GetUtcNow();
        var burst = _frameGenerator.GenerateVehicleBurst(
            gateId,
            plate,
            startUtc,
            frameCount: frameCount,
            blurryFrames: injectBlurryFrames,
            injectOcrConfusion: injectOcrConfusion,
            includeImageDataUrl: includeImageDataUrl,
            rentFromPool: true);

        try
        {
            var outcomes = new List<FrameProcessingOutcome>(burst.Count);
            foreach (var frame in burst)
            {
                var outcome = await ProcessSingleFrameAsync(frame, cancellationToken).ConfigureAwait(false);
                outcomes.Add(outcome);

                if (outcome.Decision is not null)
                {
                    break;
                }
            }

            return outcomes;
        }
        finally
        {
            foreach (var frame in burst)
            {
                frame.ReleaseBuffer();
            }
        }
    }

    public async Task PublishSyncStateAsync(CancellationToken cancellationToken = default)
    {
        var counts = await _storage.GetOutboxCountsAsync(cancellationToken).ConfigureAwait(false);
        _metrics.UpdatePendingOutbox(counts.Pending);

        _sseHub.Publish("sync.state", new
        {
            offlineSimulated = _networkFaultToggle.IsOfflineSimulated,
            pendingCount = counts.Pending,
            sentCount = counts.Sent,
            deadLetterCount = counts.DeadLetter,
            targetMode = _outboxSyncService.TargetName
        });
    }

    private async Task PublishTelemetryAndSideEffectsAsync(
        FrameProcessingOutcome outcome,
        CancellationToken cancellationToken)
    {
        _metrics.RecordFrameProcessed(outcome);

        if (outcome.Decision is not null)
        {
            _barrierActuator.UpdateState(outcome.Decision);
        }

        _sseHub.Publish("frame.processed", new
        {
            gateId = outcome.GateId,
            frameIndex = outcome.FrameIndex,
            rawOcr = outcome.Inference.RawOcrText,
            normalizedPlate = outcome.Normalization.NormalizedPlate,
            plateFormat = outcome.Normalization.Format.ToString(),
            correctionCount = outcome.Normalization.CorrectionCount,
            confidence = Math.Round(outcome.Normalization.IsValid ? outcome.Normalization.AdjustedConfidence : outcome.Inference.RawConfidence, 4),
            bbox = outcome.Inference.BoundingBox,
            imageDataUrl = outcome.ImageDataUrl,
            timingsMs = new
            {
                preprocess = Math.Round(outcome.StageTimings.PreprocessMs, 3),
                detect = Math.Round(outcome.StageTimings.DetectMs, 3),
                ocr = Math.Round(outcome.StageTimings.OcrMs, 3),
                consensusAndDecision = Math.Round(outcome.StageTimings.ConsensusAndDecisionMs, 3),
                sqliteCommit = Math.Round(outcome.StageTimings.SqliteCommitMs, 3),
                total = Math.Round(outcome.StageTimings.TotalMs, 3)
            }
        });

        _sseHub.Publish("consensus.updated", new
        {
            gateId = outcome.GateId,
            status = outcome.Consensus.Status.ToString(),
            winningPlate = outcome.Consensus.WinningPlate,
            isFastTrack = outcome.Consensus.IsFastTrack,
            candidates = outcome.Consensus.Candidates.Select(c => new
            {
                plate = c.Plate,
                votes = c.Votes,
                weightedScore = Math.Round(c.WeightedScore, 3),
                averageConfidence = Math.Round(c.AverageConfidence, 3)
            })
        });

        if (outcome.Decision is not null)
        {
            var d = outcome.Decision;
            _sseHub.Publish("gate.decision", new
            {
                passageId = d.PassageId,
                gateId = d.GateId,
                plate = d.Plate,
                plateFormat = d.PlateFormat.ToString(),
                vehicleType = d.VehicleType.ToString(),
                decision = d.Outcome.ToString(),
                reason = d.Reason.ToString(),
                barrierState = d.BarrierState.ToString(),
                barrierOpened = d.ShouldOpenBarrier,
                offlineMode = outcome.OfflineMode,
                confidence = Math.Round(d.Confidence, 4),
                votesCount = d.VotesCount,
                totalLatencyMs = Math.Round(outcome.StageTimings.TotalMs, 3),
                decidedAtUtc = d.DecidedAtUtc
            });

            await PublishSyncStateAsync(cancellationToken).ConfigureAwait(false);
        }

        var snap = _metrics.GetSnapshot();
        _sseHub.Publish("metrics.tick", new
        {
            p50Ms = snap.P50Ms,
            p95Ms = snap.P95Ms,
            p99Ms = snap.P99Ms,
            stageAveragesMs = snap.StageAveragesMs,
            framesProcessed = snap.FramesProcessed,
            totalAllowed = snap.TotalAllowed,
            totalDenied = snap.TotalDenied,
            totalDebounced = snap.TotalDebounced,
            totalCorrections = snap.TotalCorrections
        });
    }
}
