using GateSight.Domain.Plates;

namespace GateSight.Domain.Consensus;

public readonly record struct FrameObservation(
    string GateId,
    string? Plate,
    PlateFormat Format,
    double AdjustedConfidence,
    BoundingBox BoundingBox,
    DateTimeOffset TimestampUtc = default,
    bool IsValid = true);
