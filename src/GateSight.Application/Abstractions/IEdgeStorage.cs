using GateSight.Domain.Decisions;
using GateSight.Domain.Events;
using GateSight.Domain.Plates;
using GateSight.Domain.Policies;

namespace GateSight.Application.Abstractions;

public sealed record GatePassageRecord(
    Guid PassageId,
    string GateId,
    string Plate,
    PlateFormat PlateFormat,
    VehicleType VehicleType,
    DecisionOutcome Decision,
    double Confidence,
    int VotesCount,
    bool OfflineMode,
    StageTimings StageTimings,
    DateTimeOffset CapturedAtUtc);

public readonly record struct OutboxCounts(int Pending, int Sent, int DeadLetter);

public readonly record struct RetentionCleanupResult(
    int DeletedSentOutboxRows,
    bool CheckpointExecuted,
    int DeletedPassageRows = 0);

public interface IEdgeStorage
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlatePolicy>> LoadPoliciesAsync(CancellationToken cancellationToken = default);
    Task<PlatePolicy> UpsertPolicyAsync(PlatePolicy policy, CancellationToken cancellationToken = default);
    Task<int> BulkUpsertPoliciesAsync(IReadOnlyList<PlatePolicy> policies, CancellationToken cancellationToken = default);
    Task<bool> DeletePolicyAsync(string normalizedPlate, CancellationToken cancellationToken = default);

    Task RecordPassageAndOutboxAsync(
        GatePassageRecord passage,
        OutboxMessage? outboxMessage,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GatePassageRecord>> GetRecentPassagesAsync(
        int limit = 50,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OutboxMessage>> GetDueOutboxMessagesAsync(
        DateTimeOffset utcNow,
        int batchSize = 20,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<OutboxMessage>> GetRecentOutboxMessagesAsync(
        int limit = 50,
        CancellationToken cancellationToken = default);

    Task<OutboxCounts> GetOutboxCountsAsync(CancellationToken cancellationToken = default);

    Task MarkOutboxSentAsync(Guid eventId, DateTimeOffset sentAtUtc, CancellationToken cancellationToken = default);

    Task MarkOutboxRetryAsync(
        Guid eventId,
        int attemptCount,
        DateTimeOffset nextAttemptUtc,
        string error,
        CancellationToken cancellationToken = default);

    Task MarkOutboxDeadLetterAsync(
        Guid eventId,
        int attemptCount,
        string error,
        CancellationToken cancellationToken = default);

    Task<int> ResetPendingAttemptsToNowAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default);
    Task<int> ReplayDeadLettersAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default);

    Task<RetentionCleanupResult> CleanupSentOutboxAndCheckpointAsync(
        DateTimeOffset olderThanUtc,
        CancellationToken cancellationToken = default,
        DateTimeOffset? passagesOlderThanUtc = null);
}
