using GateSight.Application.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GateSight.Inference.Onnx;

public sealed class OnnxWarmupHostedService : IHostedService
{
    private readonly IAnprEngine _anprEngine;
    private readonly ILogger<OnnxWarmupHostedService> _logger;

    public OnnxWarmupHostedService(
        IAnprEngine anprEngine,
        ILogger<OnnxWarmupHostedService> logger)
    {
        _anprEngine = anprEngine ?? throw new ArgumentNullException(nameof(anprEngine));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Warming up ANPR inference engine ({Provider})...", _anprEngine.ProviderName);
        await _anprEngine.WarmupAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("ANPR inference engine ({Provider}) warm-up completed.", _anprEngine.ProviderName);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
