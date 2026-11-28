using GateSight.Application.Pipeline;
using GateSight.Edge.Api.Services;

namespace GateSight.Edge.Api.Workers;

public sealed class FrameConsumerWorker : BackgroundService
{
    private readonly FrameIngestionChannel _channel;
    private readonly GateOrchestratorService _orchestrator;
    private readonly ILogger<FrameConsumerWorker> _logger;
    private readonly CancellationTokenSource _shutdownDeadlineCts = new();

    public FrameConsumerWorker(
        FrameIngestionChannel channel,
        GateOrchestratorService orchestrator,
        ILogger<FrameConsumerWorker> logger)
    {
        _channel = channel;
        _orchestrator = orchestrator;
        _logger = logger;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _channel.Complete();
        await using var _ = cancellationToken.Register(static state => ((CancellationTokenSource)state!).Cancel(), _shutdownDeadlineCts);
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var _ = stoppingToken.Register(() => _channel.Complete());

        await foreach (var frame in _channel.Reader.ReadAllAsync(_shutdownDeadlineCts.Token).ConfigureAwait(false))
        {
            try
            {
                await _orchestrator.ProcessSingleFrameAsync(frame, _shutdownDeadlineCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_shutdownDeadlineCts.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unhandled failure while processing queued frame for gate {GateId}.", frame.GateId);
            }
            finally
            {
                frame.ReleaseBuffer();
            }
        }
    }

    public override void Dispose()
    {
        _shutdownDeadlineCts.Dispose();
        base.Dispose();
    }
}
