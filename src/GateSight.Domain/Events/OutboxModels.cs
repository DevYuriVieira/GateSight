namespace GateSight.Domain.Events;

public enum OutboxStatus
{
    Pending = 0,
    Sent = 1,
    DeadLetter = 2
}

public sealed record OutboxMessage(
    Guid EventId,
    string IdempotencyKey,
    string EventType,
    string PayloadJson,
    OutboxStatus Status,
    int AttemptCount,
    int MaxAttempts,
    DateTimeOffset NextAttemptUtc,
    string? LastError,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? SentAtUtc);

public sealed record VehicleAdmittedEvent(
    Guid EventId,
    Guid PassageId,
    string GateId,
    string Plate,
    string PlateFormat,
    string VehicleType,
    double Confidence,
    string Decision,
    DateTimeOffset CapturedAtUtc);

public sealed record VehicleDeniedEvent(
    Guid EventId,
    Guid PassageId,
    string GateId,
    string Plate,
    string PlateFormat,
    string Decision,
    string Reason,
    double Confidence,
    DateTimeOffset CapturedAtUtc);
