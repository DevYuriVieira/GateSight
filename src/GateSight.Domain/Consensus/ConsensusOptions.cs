namespace GateSight.Domain.Consensus;

public sealed record ConsensusOptions
{
    public int WindowDurationMs { get; init; } = 450;
    public int MinVotesRequired { get; init; } = 3;
    public double MinFrameConfidence { get; init; } = 0.65;
    public double MinWeightedScore { get; init; } = 2.40;
    public double FastTrackConfidence { get; init; } = 0.97;
    public int FastTrackMinVotes { get; init; } = 2;
    public int MaxClockSkewMs { get; init; } = 2000;
    public int MaxTrackedGates { get; init; } = 64;

    public void Validate()
    {
        if (WindowDurationMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(WindowDurationMs), "WindowDurationMs must be positive.");
        }

        if (MinVotesRequired < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MinVotesRequired), "MinVotesRequired must be at least 1.");
        }

        if (MinFrameConfidence is < 0.0 or > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(MinFrameConfidence), "MinFrameConfidence must be between 0.0 and 1.0.");
        }

        if (MinWeightedScore <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(MinWeightedScore), "MinWeightedScore must be positive.");
        }

        if (FastTrackConfidence is < 0.0 or > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(FastTrackConfidence), "FastTrackConfidence must be between 0.0 and 1.0.");
        }

        if (FastTrackMinVotes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(FastTrackMinVotes), "FastTrackMinVotes cannot be negative.");
        }

        if (MaxClockSkewMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxClockSkewMs), "MaxClockSkewMs cannot be negative.");
        }

        if (MaxTrackedGates < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTrackedGates), "MaxTrackedGates must be at least 1.");
        }
    }
}
