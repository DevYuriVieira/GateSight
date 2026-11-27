using GateSight.Domain.Plates;

namespace GateSight.Domain.Consensus;

public enum ConsensusStatus
{
    Pending = 0,
    Reached = 1,
    DroppedInvalid = 2,
    DroppedLowConfidence = 3
}

public readonly record struct CandidateScore(
    string Plate,
    PlateFormat Format,
    int Votes,
    double WeightedScore,
    double AverageConfidence);

public sealed record ConsensusResult(
    ConsensusStatus Status,
    string GateId,
    string? WinningPlate,
    PlateFormat PlateFormat,
    int VotesCount,
    double WeightedScore,
    double ConsolidatedConfidence,
    bool IsFastTrack,
    IReadOnlyList<CandidateScore> Candidates)
{
    public bool IsReached => Status == ConsensusStatus.Reached;
}
