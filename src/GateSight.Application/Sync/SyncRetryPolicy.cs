namespace GateSight.Application.Sync;

public sealed class SyncRetryPolicy
{
    private const double JitterRange = 0.20;

    private readonly TimeSpan _baseDelay;
    private readonly TimeSpan _maxDelay;
    private readonly Func<double> _nextDouble;

    public SyncRetryPolicy(
        TimeSpan? baseDelay = null,
        TimeSpan? maxDelay = null,
        Func<double>? nextDouble = null)
    {
        _baseDelay = baseDelay ?? TimeSpan.FromSeconds(1);
        _maxDelay = maxDelay ?? TimeSpan.FromSeconds(30);
        _nextDouble = nextDouble ?? (() => Random.Shared.NextDouble());

        if (_baseDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(baseDelay), "Base delay must be positive.");
        }

        if (_maxDelay < _baseDelay)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDelay), "Max delay must be >= base delay.");
        }
    }

    public TimeSpan MaxDelay => _maxDelay;

    public TimeSpan ComputeDelay(int attemptNumber)
    {
        var exponent = Math.Clamp(attemptNumber - 1, 0, 10);
        var rawSeconds = _baseDelay.TotalSeconds * (1 << exponent);
        var cappedSeconds = Math.Min(rawSeconds, _maxDelay.TotalSeconds);

        var jitterFactor = 1.0 + ((_nextDouble() * 2.0 - 1.0) * JitterRange);
        return TimeSpan.FromSeconds(Math.Max(0.1, cappedSeconds * jitterFactor));
    }
}
