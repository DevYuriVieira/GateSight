using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using Xunit;

namespace GateSight.UnitTests.Sync;

[Trait("TestLevel", "Unit")]
[Trait("TestType", "Functional")]
[Trait("TestTechnique", "WhiteBox")]
public sealed class SyncRetryPolicyAndChannelTests
{
    [Fact]
    public void SyncRetryPolicy_AppliesExponentialBackoffCappedAt30SecondsWithJitterBounds()
    {
        var noJitter = new SyncRetryPolicy(nextDouble: () => 0.5);
        Assert.Equal(TimeSpan.FromSeconds(1), noJitter.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(2), noJitter.ComputeDelay(2));
        Assert.Equal(TimeSpan.FromSeconds(4), noJitter.ComputeDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(8), noJitter.ComputeDelay(4));
        Assert.Equal(TimeSpan.FromSeconds(16), noJitter.ComputeDelay(5));
        Assert.Equal(TimeSpan.FromSeconds(30), noJitter.ComputeDelay(6));
        Assert.Equal(TimeSpan.FromSeconds(30), noJitter.ComputeDelay(10));

        var minJitter = new SyncRetryPolicy(nextDouble: () => 0.0);
        var maxJitter = new SyncRetryPolicy(nextDouble: () => 1.0);
        Assert.Equal(TimeSpan.FromSeconds(24), minJitter.ComputeDelay(6));
        Assert.Equal(TimeSpan.FromSeconds(36), maxJitter.ComputeDelay(6));
    }

    [Fact]
    public async Task FrameIngestionChannel_DropsOldestUnderBackpressureAndTracksCount()
    {
        var channel = new FrameIngestionChannel(capacity: 2);
        var now = DateTimeOffset.UtcNow;

        for (var i = 0; i < 5; i++)
        {
            Assert.True(channel.TryEnqueue(new FrameEnvelope("GATE-N1", [], 1, 1, now.AddMilliseconds(i * 10), FrameIndex: i)));
        }

        Assert.Equal(3, channel.DroppedBackpressureCount);

        var firstRemaining = await channel.Reader.ReadAsync();
        var secondRemaining = await channel.Reader.ReadAsync();
        Assert.Equal(3, firstRemaining.FrameIndex);
        Assert.Equal(4, secondRemaining.FrameIndex);
    }
}
