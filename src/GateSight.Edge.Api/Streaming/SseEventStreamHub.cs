using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;

namespace GateSight.Edge.Api.Streaming;

public readonly record struct SseEventMessage(string EventName, string PayloadJson);

public sealed class SseEventStreamHub
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly ConcurrentDictionary<Guid, Channel<SseEventMessage>> _subscribers = new();

    public int SubscriberCount => _subscribers.Count;

    public (Guid SubscriptionId, ChannelReader<SseEventMessage> Reader) Subscribe()
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<SseEventMessage>(new BoundedChannelOptions(64)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        _subscribers[id] = channel;
        return (id, channel.Reader);
    }

    public void Unsubscribe(Guid subscriptionId)
    {
        if (_subscribers.TryRemove(subscriptionId, out var channel))
        {
            channel.Writer.TryComplete();
        }
    }

    public void Publish<T>(string eventName, T payload)
    {
        if (_subscribers.IsEmpty)
        {
            return;
        }

        var json = JsonSerializer.Serialize(payload, SerializerOptions);
        var message = new SseEventMessage(eventName, json);

        foreach (var subscriber in _subscribers.Values)
        {
            subscriber.Writer.TryWrite(message);
        }
    }
}
