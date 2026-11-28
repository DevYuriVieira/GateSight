using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Plates;

namespace GateSight.Application.Pipeline;

public sealed record StageAveragesDto(
    double Preprocess,
    double Detect,
    double Ocr,
    double ConsensusAndDecision,
    double SqliteCommit);

public sealed record PipelineMetricsSnapshot(
    double P50Ms,
    double P95Ms,
    double P99Ms,
    StageAveragesDto StageAveragesMs,
    long FramesProcessed,
    long TotalAllowed,
    long TotalDenied,
    long TotalDebounced,
    long TotalCorrections,
    long DroppedBackpressure,
    long DroppedLowConfidence,
    long DroppedInvalid);

public sealed class PipelineMetrics : IDisposable
{
    public const string MeterName = "GateSight.Metrics";

    private const int RollingCapacity = 256;
    private const int MaxDistinctGateLabels = 64;

    private readonly Meter _meter;
    private readonly Histogram<double> _stageDurationMs;
    private readonly Histogram<double> _totalDurationMs;
    private readonly Counter<long> _decisionsTotal;
    private readonly Counter<long> _framesDroppedTotal;
    private readonly Counter<long> _ocrCorrectionsTotal;
    private readonly Counter<long> _syncAttemptsTotal;
    private readonly ConcurrentDictionary<string, string> _knownGateLabels = new(StringComparer.OrdinalIgnoreCase);

    private readonly Lock _rollingLock = new();
    private readonly double[] _totalSamples = new double[RollingCapacity];
    private readonly StageTimings[] _stageSamples = new StageTimings[RollingCapacity];
    private int _sampleWriteIndex;
    private int _sampleCount;

    private int _pendingOutboxCount;
    private long _framesProcessed;
    private long _totalAllowed;
    private long _totalDenied;
    private long _totalDebounced;
    private long _totalCorrections;
    private long _droppedBackpressure;
    private long _droppedLowConfidence;
    private long _droppedInvalid;

    public PipelineMetrics()
    {
        _meter = new Meter(MeterName, "1.0.0");

        _stageDurationMs = _meter.CreateHistogram<double>(
            "gatesight.pipeline.stage_duration_ms",
            description: "Latency per edge pipeline stage in milliseconds.");

        _totalDurationMs = _meter.CreateHistogram<double>(
            "gatesight.pipeline.total_duration_ms",
            description: "End-to-end edge processing latency in milliseconds.");

        _decisionsTotal = _meter.CreateCounter<long>(
            "gatesight.decisions.total",
            description: "Total gate access decisions by outcome.");

        _framesDroppedTotal = _meter.CreateCounter<long>(
            "gatesight.frames.dropped_total",
            description: "Frames dropped due to backpressure, low confidence, or invalid plate.");

        _ocrCorrectionsTotal = _meter.CreateCounter<long>(
            "gatesight.ocr.corrections_total",
            description: "OCR readings recovered by Mercosul/Legacy positional correction.");

        _syncAttemptsTotal = _meter.CreateCounter<long>(
            "gatesight.outbox.sync_attempts_total",
            description: "Asynchronous outbox sync dispatch outcomes.");

        _meter.CreateObservableGauge(
            "gatesight.outbox.pending",
            () => Volatile.Read(ref _pendingOutboxCount),
            description: "Current pending outbox events awaiting sync.");
    }

    public void UpdatePendingOutbox(int count) =>
        Volatile.Write(ref _pendingOutboxCount, Math.Max(0, count));

    public void RecordFrameProcessed(FrameProcessingOutcome outcome)
    {
        Interlocked.Increment(ref _framesProcessed);

        var t = outcome.StageTimings;
        _stageDurationMs.Record(t.PreprocessMs, new KeyValuePair<string, object?>("stage", "preprocess"));
        _stageDurationMs.Record(t.DetectMs, new KeyValuePair<string, object?>("stage", "detect"));
        _stageDurationMs.Record(t.OcrMs, new KeyValuePair<string, object?>("stage", "ocr"));
        _stageDurationMs.Record(t.ConsensusAndDecisionMs, new KeyValuePair<string, object?>("stage", "decision"));
        if (t.SqliteCommitMs > 0.0)
        {
            _stageDurationMs.Record(t.SqliteCommitMs, new KeyValuePair<string, object?>("stage", "sqlite_commit"));
        }

        var decisionTag = outcome.Decision?.Outcome.ToString() ?? outcome.Consensus.Status.ToString();
        _totalDurationMs.Record(
            t.TotalMs,
            new KeyValuePair<string, object?>("provider", outcome.Inference.ProviderName.ToLowerInvariant()),
            new KeyValuePair<string, object?>("decision", decisionTag));

        if (outcome.Normalization.IsValid && outcome.Normalization.CorrectionCount > 0)
        {
            var formatTag = outcome.Normalization.Format == PlateFormat.Mercosul ? "mercosul" : "legacy";
            _ocrCorrectionsTotal.Add(1, new KeyValuePair<string, object?>("format", formatTag));
            Interlocked.Increment(ref _totalCorrections);
        }

        if (outcome.Consensus.Status == Domain.Consensus.ConsensusStatus.DroppedInvalid)
        {
            RecordFrameDropped("invalid_plate");
        }
        else if (outcome.Consensus.Status == Domain.Consensus.ConsensusStatus.DroppedLowConfidence)
        {
            RecordFrameDropped("low_confidence");
        }

        if (outcome.Decision is not null)
        {
            var d = outcome.Decision;
            var gateLabel = ResolveBoundedGateLabel(d.GateId);
            _decisionsTotal.Add(
                1,
                new KeyValuePair<string, object?>("gate_id", gateLabel),
                new KeyValuePair<string, object?>("outcome", d.Outcome.ToString()),
                new KeyValuePair<string, object?>("offline_mode", outcome.OfflineMode ? "true" : "false"));

            switch (d.Outcome)
            {
                case DecisionOutcome.Allow:
                    Interlocked.Increment(ref _totalAllowed);
                    break;
                case DecisionOutcome.DenyBlacklisted:
                case DecisionOutcome.DenyUnknown:
                    Interlocked.Increment(ref _totalDenied);
                    break;
                case DecisionOutcome.DebounceIgnored:
                    Interlocked.Increment(ref _totalDebounced);
                    break;
            }
        }

        lock (_rollingLock)
        {
            _totalSamples[_sampleWriteIndex] = t.TotalMs;
            _stageSamples[_sampleWriteIndex] = t;
            _sampleWriteIndex = (_sampleWriteIndex + 1) % RollingCapacity;
            if (_sampleCount < RollingCapacity)
            {
                _sampleCount++;
            }
        }
    }

    public void RecordFrameDropped(string reason)
    {
        _framesDroppedTotal.Add(1, new KeyValuePair<string, object?>("reason", reason));
        switch (reason)
        {
            case "backpressure":
                Interlocked.Increment(ref _droppedBackpressure);
                break;
            case "low_confidence":
                Interlocked.Increment(ref _droppedLowConfidence);
                break;
            case "invalid_plate":
                Interlocked.Increment(ref _droppedInvalid);
                break;
        }
    }

    public void RecordSyncAttempt(string target, string result) =>
        _syncAttemptsTotal.Add(
            1,
            new KeyValuePair<string, object?>("target", target),
            new KeyValuePair<string, object?>("result", result));

    public PipelineMetricsSnapshot GetSnapshot()
    {
        double[] copy;
        double sumPre = 0, sumDet = 0, sumOcr = 0, sumDec = 0, sumSql = 0;
        int count;

        lock (_rollingLock)
        {
            count = _sampleCount;
            if (count == 0)
            {
                return new PipelineMetricsSnapshot(
                    0, 0, 0,
                    new StageAveragesDto(0, 0, 0, 0, 0),
                    Volatile.Read(ref _framesProcessed),
                    Volatile.Read(ref _totalAllowed),
                    Volatile.Read(ref _totalDenied),
                    Volatile.Read(ref _totalDebounced),
                    Volatile.Read(ref _totalCorrections),
                    Volatile.Read(ref _droppedBackpressure),
                    Volatile.Read(ref _droppedLowConfidence),
                    Volatile.Read(ref _droppedInvalid));
            }

            copy = new double[count];
            Array.Copy(_totalSamples, copy, count);
            for (var i = 0; i < count; i++)
            {
                var s = _stageSamples[i];
                sumPre += s.PreprocessMs;
                sumDet += s.DetectMs;
                sumOcr += s.OcrMs;
                sumDec += s.ConsensusAndDecisionMs;
                sumSql += s.SqliteCommitMs;
            }
        }

        Array.Sort(copy);
        return new PipelineMetricsSnapshot(
            P50Ms: Math.Round(Percentile(copy, 0.50), 3),
            P95Ms: Math.Round(Percentile(copy, 0.95), 3),
            P99Ms: Math.Round(Percentile(copy, 0.99), 3),
            StageAveragesMs: new StageAveragesDto(
                Math.Round(sumPre / count, 3),
                Math.Round(sumDet / count, 3),
                Math.Round(sumOcr / count, 3),
                Math.Round(sumDec / count, 3),
                Math.Round(sumSql / count, 3)),
            FramesProcessed: Volatile.Read(ref _framesProcessed),
            TotalAllowed: Volatile.Read(ref _totalAllowed),
            TotalDenied: Volatile.Read(ref _totalDenied),
            TotalDebounced: Volatile.Read(ref _totalDebounced),
            TotalCorrections: Volatile.Read(ref _totalCorrections),
            DroppedBackpressure: Volatile.Read(ref _droppedBackpressure),
            DroppedLowConfidence: Volatile.Read(ref _droppedLowConfidence),
            DroppedInvalid: Volatile.Read(ref _droppedInvalid));
    }

    private string ResolveBoundedGateLabel(string gateId)
    {
        if (_knownGateLabels.TryGetValue(gateId, out var existing))
        {
            return existing;
        }

        if (_knownGateLabels.Count >= MaxDistinctGateLabels)
        {
            return "other";
        }

        var normalized = gateId.Trim().ToUpperInvariant();
        return _knownGateLabels.GetOrAdd(gateId, normalized);
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0)
        {
            return 0.0;
        }

        var index = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    public void Dispose() => _meter.Dispose();
}
