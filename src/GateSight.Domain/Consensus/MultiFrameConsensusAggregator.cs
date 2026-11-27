using System.Collections.Concurrent;
using GateSight.Domain.Plates;

namespace GateSight.Domain.Consensus;

/// <summary>
/// Thread-safe sliding-window multi-frame consensus aggregator partitioned by <c>GateId</c>.
/// Implements confidence-weighted voting, tie protection, and high-confidence consecutive fast-track.
/// </summary>
public sealed class MultiFrameConsensusAggregator
{
    private const double ScoreTieEpsilon = 1e-9;

    private readonly ConsensusOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _windowDuration;
    private readonly ConcurrentDictionary<string, GateWindowState> _gateStates = new(StringComparer.OrdinalIgnoreCase);

    public MultiFrameConsensusAggregator(
        ConsensusOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _options = options ?? new ConsensusOptions();
        _options.Validate();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _windowDuration = TimeSpan.FromMilliseconds(_options.WindowDurationMs);
    }

    public ConsensusResult Observe(
        string gateId,
        string? plate,
        PlateFormat format,
        double adjustedConfidence,
        BoundingBox boundingBox = default,
        bool isValid = true)
    {
        var observation = new FrameObservation(
            gateId,
            plate,
            format,
            adjustedConfidence,
            boundingBox,
            _timeProvider.GetUtcNow(),
            isValid);

        return Observe(in observation);
    }

    public ConsensusResult Observe(in FrameObservation observation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(observation.GateId);

        var gateState = _gateStates.GetOrAdd(observation.GateId, static _ => new GateWindowState());

        lock (gateState.SyncLock)
        {
            var effectiveTimestamp = observation.TimestampUtc == default
                ? _timeProvider.GetUtcNow()
                : observation.TimestampUtc;

            var referenceNow = effectiveTimestamp > gateState.LatestTimestamp
                ? effectiveTimestamp
                : gateState.LatestTimestamp;

            if (referenceNow == DateTimeOffset.MinValue)
            {
                referenceNow = effectiveTimestamp;
            }

            var cutoff = referenceNow - _windowDuration;
            EvictExpired(gateState, cutoff);

            if (!observation.IsValid || string.IsNullOrWhiteSpace(observation.Plate))
            {
                return BuildNonReachedResult(ConsensusStatus.DroppedInvalid, observation.GateId, gateState);
            }

            if (double.IsNaN(observation.AdjustedConfidence) ||
                observation.AdjustedConfidence < _options.MinFrameConfidence)
            {
                return BuildNonReachedResult(ConsensusStatus.DroppedLowConfidence, observation.GateId, gateState);
            }

            // Ignore already-expired out-of-order frames
            if (effectiveTimestamp < cutoff)
            {
                return BuildNonReachedResult(ConsensusStatus.Pending, observation.GateId, gateState);
            }

            if (effectiveTimestamp > gateState.LatestTimestamp)
            {
                gateState.LatestTimestamp = effectiveTimestamp;
            }

            var clampedConfidence = Math.Clamp(observation.AdjustedConfidence, 0.0, 1.0);
            gateState.Entries.Add(new WindowEntry(
                observation.Plate,
                observation.Format,
                clampedConfidence,
                effectiveTimestamp));

            // 1. Check Fast-Track: N consecutive high-confidence frames agreeing on the same plate
            if (_options.FastTrackMinVotes > 0 && IsFastTrackTriggered(gateState, observation.Plate))
            {
                var candidates = AggregateCandidates(gateState);
                var winner = FindCandidate(candidates, observation.Plate);
                gateState.Clear();

                return new ConsensusResult(
                    Status: ConsensusStatus.Reached,
                    GateId: observation.GateId,
                    WinningPlate: winner.Plate,
                    PlateFormat: winner.Format,
                    VotesCount: winner.Votes,
                    WeightedScore: winner.WeightedScore,
                    ConsolidatedConfidence: winner.AverageConfidence,
                    IsFastTrack: true,
                    Candidates: candidates);
            }

            // 2. Standard confidence-weighted quorum with strict leader tie-protection
            var aggregated = AggregateCandidates(gateState);
            if (aggregated.Length > 0)
            {
                var leader = aggregated[0];
                var meetsQuorum = leader.Votes >= _options.MinVotesRequired &&
                                  leader.WeightedScore >= _options.MinWeightedScore - ScoreTieEpsilon;

                if (meetsQuorum && !IsTiedWithRunnerUp(aggregated))
                {
                    gateState.Clear();

                    return new ConsensusResult(
                        Status: ConsensusStatus.Reached,
                        GateId: observation.GateId,
                        WinningPlate: leader.Plate,
                        PlateFormat: leader.Format,
                        VotesCount: leader.Votes,
                        WeightedScore: leader.WeightedScore,
                        ConsolidatedConfidence: leader.AverageConfidence,
                        IsFastTrack: false,
                        Candidates: aggregated);
                }
            }

            return new ConsensusResult(
                Status: ConsensusStatus.Pending,
                GateId: observation.GateId,
                WinningPlate: null,
                PlateFormat: PlateFormat.Unknown,
                VotesCount: 0,
                WeightedScore: 0.0,
                ConsolidatedConfidence: 0.0,
                IsFastTrack: false,
                Candidates: aggregated);
        }
    }

    public IReadOnlyList<CandidateScore> GetActiveCandidates(string gateId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateId);

        if (!_gateStates.TryGetValue(gateId, out var gateState))
        {
            return Array.Empty<CandidateScore>();
        }

        lock (gateState.SyncLock)
        {
            var cutoff = _timeProvider.GetUtcNow() - _windowDuration;
            EvictExpired(gateState, cutoff);
            return AggregateCandidates(gateState);
        }
    }

    public void ResetGate(string gateId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateId);

        if (_gateStates.TryGetValue(gateId, out var gateState))
        {
            lock (gateState.SyncLock)
            {
                gateState.Clear();
            }
        }
    }

    private static void EvictExpired(GateWindowState gateState, DateTimeOffset cutoff)
    {
        var entries = gateState.Entries;
        var writeIdx = 0;

        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].TimestampUtc >= cutoff)
            {
                if (writeIdx != i)
                {
                    entries[writeIdx] = entries[i];
                }

                writeIdx++;
            }
        }

        if (writeIdx < entries.Count)
        {
            entries.RemoveRange(writeIdx, entries.Count - writeIdx);
        }

        if (entries.Count == 0)
        {
            gateState.LatestTimestamp = DateTimeOffset.MinValue;
        }
    }

    private bool IsFastTrackTriggered(GateWindowState gateState, string plate)
    {
        var entries = gateState.Entries;
        if (entries.Count < _options.FastTrackMinVotes)
        {
            return false;
        }

        var startIndex = entries.Count - _options.FastTrackMinVotes;
        for (var i = startIndex; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (!string.Equals(entry.Plate, plate, StringComparison.Ordinal) ||
                entry.AdjustedConfidence < _options.FastTrackConfidence)
            {
                return false;
            }
        }

        return true;
    }

    private static CandidateScore[] AggregateCandidates(GateWindowState gateState)
    {
        var entries = gateState.Entries;
        if (entries.Count == 0)
        {
            return Array.Empty<CandidateScore>();
        }

        var scratch = gateState.AggregationScratch;
        scratch.Clear();

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (scratch.TryGetValue(entry.Plate, out var acc))
            {
                scratch[entry.Plate] = new MutableScore(
                    entry.Format,
                    acc.Votes + 1,
                    acc.WeightedScore + entry.AdjustedConfidence);
            }
            else
            {
                scratch[entry.Plate] = new MutableScore(
                    entry.Format,
                    1,
                    entry.AdjustedConfidence);
            }
        }

        var result = new CandidateScore[scratch.Count];
        var index = 0;
        foreach (var (plate, acc) in scratch)
        {
            result[index++] = new CandidateScore(
                plate,
                acc.Format,
                acc.Votes,
                acc.WeightedScore,
                acc.WeightedScore / acc.Votes);
        }

        if (result.Length > 1)
        {
            Array.Sort(result, static (a, b) =>
            {
                var scoreDiff = b.WeightedScore - a.WeightedScore;
                if (Math.Abs(scoreDiff) > ScoreTieEpsilon)
                {
                    return scoreDiff > 0 ? 1 : -1;
                }

                var voteDiff = b.Votes.CompareTo(a.Votes);
                if (voteDiff != 0)
                {
                    return voteDiff;
                }

                return string.CompareOrdinal(a.Plate, b.Plate);
            });
        }

        return result;
    }

    private static bool IsTiedWithRunnerUp(CandidateScore[] sortedCandidates)
    {
        if (sortedCandidates.Length < 2)
        {
            return false;
        }

        var first = sortedCandidates[0];
        var second = sortedCandidates[1];

        return Math.Abs(first.WeightedScore - second.WeightedScore) <= ScoreTieEpsilon &&
               first.Votes == second.Votes;
    }

    private static CandidateScore FindCandidate(CandidateScore[] candidates, string plate)
    {
        for (var i = 0; i < candidates.Length; i++)
        {
            if (string.Equals(candidates[i].Plate, plate, StringComparison.Ordinal))
            {
                return candidates[i];
            }
        }

        throw new InvalidOperationException($"Expected candidate '{plate}' was not found in aggregation.");
    }

    private static ConsensusResult BuildNonReachedResult(
        ConsensusStatus status,
        string gateId,
        GateWindowState gateState)
    {
        var candidates = AggregateCandidates(gateState);
        return new ConsensusResult(
            Status: status,
            GateId: gateId,
            WinningPlate: null,
            PlateFormat: PlateFormat.Unknown,
            VotesCount: 0,
            WeightedScore: 0.0,
            ConsolidatedConfidence: 0.0,
            IsFastTrack: false,
            Candidates: candidates);
    }

    private readonly record struct WindowEntry(
        string Plate,
        PlateFormat Format,
        double AdjustedConfidence,
        DateTimeOffset TimestampUtc);

    private readonly record struct MutableScore(
        PlateFormat Format,
        int Votes,
        double WeightedScore);

    private sealed class GateWindowState
    {
        public Lock SyncLock { get; } = new();
        public List<WindowEntry> Entries { get; } = new(8);
        public Dictionary<string, MutableScore> AggregationScratch { get; } = new(4, StringComparer.Ordinal);
        public DateTimeOffset LatestTimestamp { get; set; } = DateTimeOffset.MinValue;

        public void Clear()
        {
            Entries.Clear();
            AggregationScratch.Clear();
            LatestTimestamp = DateTimeOffset.MinValue;
        }
    }
}
