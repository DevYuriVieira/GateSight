namespace GateSight.Application.Sync;

public sealed class NetworkFaultToggle
{
    private int _isOfflineSimulated;

    public bool IsOfflineSimulated => Volatile.Read(ref _isOfflineSimulated) == 1;

    public bool SetOffline(bool offline)
    {
        var target = offline ? 1 : 0;
        var previous = Interlocked.Exchange(ref _isOfflineSimulated, target);
        return previous != target;
    }
}
