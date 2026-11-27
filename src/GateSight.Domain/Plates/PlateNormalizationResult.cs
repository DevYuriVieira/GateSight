namespace GateSight.Domain.Plates;

public readonly record struct PlateNormalizationResult(
    bool IsValid,
    string? NormalizedPlate,
    PlateFormat Format,
    int CorrectionCount,
    double AdjustedConfidence)
{
    public static PlateNormalizationResult Invalid { get; } =
        new(false, null, PlateFormat.Unknown, 0, 0.0);
}
