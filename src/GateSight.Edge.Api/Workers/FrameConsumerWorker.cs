using GateSight.Application.Pipeline;
using GateSight.Edge.Api.Services;

namespace GateSight.Edge.Api.Workers;

public sealed class FrameConsumerWorker : BackgroundService
{
    private readonly FrameIngestionChannel _channel;
    private readonly GateOrchestratorService _orchestrator;
    private readonly ILogger<FrameConsumerWorker> _logger;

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
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var _ = stoppingToken.Register(() => _channel.Complete());

        await foreach (var frame in _channel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            try
            {
                await _orchestrator.ProcessSingleFrameAsync(frame, CancellationToken.None).ConfigureAwait(false);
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
}
