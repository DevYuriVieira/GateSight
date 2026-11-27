using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using Microsoft.Extensions.Logging;

namespace GateSight.Application.Sync;

public sealed record OutboxSyncOptions
{
    public int BatchSize { get; init; } = 20;
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);
}

public readonly record struct OutboxDrainBatchResult(
    int Processed,
    int Sent,
    int Retried,
    int DeadLettered,
    int DeferredOffline);

public sealed class OutboxSyncService : IDisposable
{
    private readonly IEdgeStorage _storage;
    private readonly ISyncTarget _syncTarget;
    private readonly NetworkFaultToggle _networkFaultToggle;
    private readonly SyncRetryPolicy _retryPolicy;
    private readonly OutboxSyncOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<OutboxSyncService> _logger;
    private readonly PipelineMetrics? _metrics;
    private readonly SemaphoreSlim _signal = new(0, 1);

    public OutboxSyncService(
        IEdgeStorage storage,
        ISyncTarget syncTarget,
        NetworkFaultToggle networkFaultToggle,
        SyncRetryPolicy retryPolicy,
        ILogger<OutboxSyncService> logger,
        OutboxSyncOptions? options = null,
        TimeProvider? timeProvider = null,
        PipelineMetrics? metrics = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _syncTarget = syncTarget ?? throw new ArgumentNullException(nameof(syncTarget));
        _networkFaultToggle = networkFaultToggle ?? throw new ArgumentNullException(nameof(networkFaultToggle));
        _retryPolicy = retryPolicy ?? throw new ArgumentNullException(nameof(retryPolicy));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new OutboxSyncOptions();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _metrics = metrics;
    }

    public string TargetName => _syncTarget.TargetName;

    public void NotifyPendingWork()
    {
        if (_signal.CurrentCount == 0)
        {
            try
            {
                _signal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    public async Task<int> TriggerImmediateDrainAsync(CancellationToken cancellationToken = default)
    {
        var resetCount = await _storage.ResetPendingAttemptsToNowAsync(_timeProvider.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        NotifyPendingWork();
        return resetCount;
    }

    public Task<bool> WaitForSignalAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _signal.WaitAsync(timeout, cancellationToken);

    public async Task<OutboxDrainBatchResult> DrainOnceAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var dueMessages = await _storage.GetDueOutboxMessagesAsync(now, _options.BatchSize, cancellationToken)
            .ConfigureAwait(false);

        if (dueMessages.Count == 0)
        {
            return default;
        }

        var sent = 0;
        var retried = 0;
        var deadLettered = 0;
        var deferredOffline = 0;

        foreach (var message in dueMessages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_networkFaultToggle.IsOfflineSimulated)
            {
                // Keep simulated outages pending without exhausting max_attempts so reconnect drains 100% of queued events.
                var delay = _retryPolicy.ComputeDelay(Math.Max(1, message.AttemptCount + 1));
                await _storage.MarkOutboxRetryAsync(
                    message.EventId,
                    message.AttemptCount,
                    _timeProvider.GetUtcNow() + delay,
                    "SimulatedNetworkOutage",
                    cancellationToken).ConfigureAwait(false);
                deferredOffline++;
                continue;
            }

            SyncDispatchResult dispatchResult;
            try
            {
                dispatchResult = await _syncTarget.SendAsync(message, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                dispatchResult = new SyncDispatchResult(false, ex.Message, IsRetryable: true);
            }

            if (dispatchResult.IsSuccess)
            {
                await _storage.MarkOutboxSentAsync(message.EventId, _timeProvider.GetUtcNow(), cancellationToken)
                    .ConfigureAwait(false);
                _metrics?.RecordSyncAttempt(_syncTarget.TargetName, "success");
                sent++;
                continue;
            }

            var nextAttemptCount = message.AttemptCount + 1;
            var error = string.IsNullOrWhiteSpace(dispatchResult.ErrorMessage)
                ? "Downstream sync target rejected event."
                : dispatchResult.ErrorMessage;

            if (!dispatchResult.IsRetryable || nextAttemptCount >= message.MaxAttempts)
            {
                await _storage.MarkOutboxDeadLetterAsync(message.EventId, nextAttemptCount, error, cancellationToken)
                    .ConfigureAwait(false);
                _metrics?.RecordSyncAttempt(_syncTarget.TargetName, "dead_letter");
                deadLettered++;
                _logger.LogWarning(
                    "Outbox event {EventId} moved to DeadLetter after {Attempts} attempts. Error: {Error}",
                    message.EventId,
                    nextAttemptCount,
                    error);
            }
            else
            {
                var delay = _retryPolicy.ComputeDelay(nextAttemptCount);
                await _storage.MarkOutboxRetryAsync(
                    message.EventId,
                    nextAttemptCount,
                    _timeProvider.GetUtcNow() + delay,
                    error,
                    cancellationToken).ConfigureAwait(false);
                _metrics?.RecordSyncAttempt(_syncTarget.TargetName, "retry");
                retried++;
            }
        }

        return new OutboxDrainBatchResult(dueMessages.Count, sent, retried, deadLettered, deferredOffline);
    }

    public void Dispose() => _signal.Dispose();
}
