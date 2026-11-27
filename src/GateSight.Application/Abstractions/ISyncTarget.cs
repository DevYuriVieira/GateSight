using GateSight.Domain.Events;

namespace GateSight.Application.Abstractions;

public sealed record SyncDispatchResult(bool IsSuccess, string? ErrorMessage = null, bool IsRetryable = true);

public interface ISyncTarget
{
    string TargetName { get; }

    Task<SyncDispatchResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default);
}
