using System.Threading.Channels;
using GateSight.Application.Abstractions;

namespace GateSight.Application.Pipeline;

public sealed class FrameIngestionChannel
{
    private readonly Channel<FrameEnvelope> _channel;
    private readonly PipelineMetrics? _metrics;
    private long _droppedBackpressureCount;

    public FrameIngestionChannel(int capacity = 16, PipelineMetrics? metrics = null)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
        }

        _metrics = metrics;

        var options = new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        };

        _channel = Channel.CreateBounded<FrameEnvelope>(options, OnItemDropped);
    }

    public long DroppedBackpressureCount => Volatile.Read(ref _droppedBackpressureCount);

    public ChannelReader<FrameEnvelope> Reader => _channel.Reader;

    public bool TryEnqueue(FrameEnvelope frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return _channel.Writer.TryWrite(frame);
    }

    public ValueTask EnqueueAsync(FrameEnvelope frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return _channel.Writer.WriteAsync(frame, cancellationToken);
    }

    public void Complete(Exception? error = null) => _channel.Writer.TryComplete(error);

    private void OnItemDropped(FrameEnvelope dropped)
    {
        Interlocked.Increment(ref _droppedBackpressureCount);
        _metrics?.RecordFrameDropped("backpressure");
        dropped.ReleaseBuffer();
    }
}
