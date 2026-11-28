using GateSight.Application.Abstractions;

namespace GateSight.Edge.Api.Workers;

public sealed record RetentionOptions
{
    public bool Enabled { get; init; } = true;
    public int SentOutboxRetentionDays { get; init; } = 7;
    public int PassageRetentionDays { get; init; } = 30;
    public int IntervalMinutes { get; init; } = 60;
}

public sealed class EdgeRetentionWorker : BackgroundService
{
    private readonly IEdgeStorage _storage;
    private readonly RetentionOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EdgeRetentionWorker> _logger;

    public EdgeRetentionWorker(
        IEdgeStorage storage,
        RetentionOptions options,
        TimeProvider timeProvider,
        ILogger<EdgeRetentionWorker> logger)
    {
        _storage = storage;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.IntervalMinutes));
        using var timer = new PeriodicTimer(interval, _timeProvider);

        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                var now = _timeProvider.GetUtcNow();
                var outboxCutoff = now.AddDays(-Math.Max(1, _options.SentOutboxRetentionDays));
                var passageCutoff = now.AddDays(-Math.Max(1, _options.PassageRetentionDays));
                var result = await _storage.CleanupSentOutboxAndCheckpointAsync(
                    outboxCutoff,
                    stoppingToken,
                    passageCutoff).ConfigureAwait(false);

                if (result.DeletedSentOutboxRows > 0 || result.DeletedPassageRows > 0)
                {
                    _logger.LogInformation(
                        "WAL retention removed {DeletedOutboxRows} sent outbox events, {DeletedPassageRows} passages, and executed TRUNCATE checkpoint.",
                        result.DeletedSentOutboxRows,
                        result.DeletedPassageRows);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WAL retention cycle failed.");
            }
        }
    }
}
