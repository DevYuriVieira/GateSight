using GateSight.Application.Sync;

namespace GateSight.Edge.Api.Workers;

public sealed class OutboxSyncWorker : BackgroundService
{
    private readonly OutboxSyncService _syncService;
    private readonly OutboxSyncOptions _options;
    private readonly ILogger<OutboxSyncWorker> _logger;

    public OutboxSyncWorker(
        OutboxSyncService syncService,
        OutboxSyncOptions options,
        ILogger<OutboxSyncWorker> logger)
    {
        _syncService = syncService ?? throw new ArgumentNullException(nameof(syncService));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var result = await _syncService.DrainOnceAsync(stoppingToken).ConfigureAwait(false);
                if (result.Processed >= _options.BatchSize && result.DeferredOffline == 0)
                {
                    continue;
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
