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

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var frame in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await _orchestrator.ProcessSingleFrameAsync(frame, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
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
}
