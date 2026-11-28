using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using GateSight.Edge.Api.Streaming;

namespace GateSight.Edge.Api.Workers;

public sealed class OutboxSyncWorker : BackgroundService
{
    private readonly OutboxSyncService _syncService;
    private readonly IEdgeStorage _storage;
    private readonly NetworkFaultToggle _networkFaultToggle;
    private readonly PipelineMetrics _metrics;
    private readonly SseEventStreamHub _sseHub;
    private readonly OutboxSyncOptions _options;
    private readonly ILogger<OutboxSyncWorker> _logger;

    public OutboxSyncWorker(
        OutboxSyncService syncService,
        IEdgeStorage storage,
        NetworkFaultToggle networkFaultToggle,
        PipelineMetrics metrics,
        SseEventStreamHub sseHub,
        OutboxSyncOptions options,
        ILogger<OutboxSyncWorker> logger)
    {
        _syncService = syncService;
        _storage = storage;
        _networkFaultToggle = networkFaultToggle;
        _metrics = metrics;
        _sseHub = sseHub;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!_networkFaultToggle.IsOfflineSimulated)
            {
                try
                {
                    var result = await _syncService.DrainOnceAsync(stoppingToken).ConfigureAwait(false);
                    if (result.Processed > 0)
                    {
                        var counts = await _storage.GetOutboxCountsAsync(stoppingToken).ConfigureAwait(false);
                        _metrics.UpdatePendingOutbox(counts.Pending);

                        _sseHub.Publish("sync.state", new
                        {
                            offlineSimulated = _networkFaultToggle.IsOfflineSimulated,
                            pendingCount = counts.Pending,
                            sentCount = counts.Sent,
                            deadLetterCount = counts.DeadLetter,
                            targetMode = _syncService.TargetName
                        });

                        if (result.Processed >= _options.BatchSize && result.DeferredOffline == 0)
                        {
                            continue;
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unexpected failure in OutboxSyncWorker cycle.");
                }
            }

            try
            {
                await _syncService.WaitForSignalAsync(_options.PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
