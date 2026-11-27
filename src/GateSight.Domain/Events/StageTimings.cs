namespace GateSight.Domain.Events;

public readonly record struct StageTimings(
    double PreprocessMs,
    double DetectMs,
    double OcrMs,
    double ConsensusAndDecisionMs,
    double SqliteCommitMs)
{
    public double TotalMs =>
        PreprocessMs + DetectMs + OcrMs + ConsensusAndDecisionMs + SqliteCommitMs;
}
