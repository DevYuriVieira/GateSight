using System.Collections.Concurrent;
using GateSight.Application.Abstractions;
using GateSight.Domain.Events;

namespace GateSight.Edge.Api.Integrations;

public sealed class LocalSinkTarget : ISyncTarget
{
    private readonly ConcurrentQueue<OutboxMessage> _received = new();
    private long _deliveredCount;

    public string TargetName => "LocalSink";
    public long DeliveredCount => Volatile.Read(ref _deliveredCount);

    public Task<SyncDispatchResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _received.Enqueue(message);
        while (_received.Count > 200)
        {
            _received.TryDequeue(out _);
        }

        Interlocked.Increment(ref _deliveredCount);
        return Task.FromResult(new SyncDispatchResult(true));
    }
}
