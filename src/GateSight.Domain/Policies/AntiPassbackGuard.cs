namespace GateSight.Domain.Policies;

public sealed class AntiPassbackGuard
{
    private const int AutoPurgeWriteThreshold = 64;

    private readonly AntiPassbackOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _syncLock = new();
    private readonly Dictionary<GatePlateKey, DateTimeOffset> _cooldowns = new(GatePlateKeyComparer.Instance);
    private readonly List<GatePlateKey> _expiredScratch = new(16);
    private int _writesSincePurge;

    public AntiPassbackGuard(
        AntiPassbackOptions? options = null,
        TimeProvider? timeProvider = null)
    {
        _options = options ?? new AntiPassbackOptions();
        _options.Validate();
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public int TrackedCount
    {
        get
        {
            lock (_syncLock)
            {
                return _cooldowns.Count;
            }
        }
    }

    public bool IsInCooldown(string gateId, string plate, out TimeSpan remainingCooldown)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(plate);

        if (_options.CooldownDuration == TimeSpan.Zero)
        {
            remainingCooldown = TimeSpan.Zero;
            return false;
        }

        var now = _timeProvider.GetUtcNow();
        var key = new GatePlateKey(gateId, plate);

        lock (_syncLock)
        {
            if (_cooldowns.TryGetValue(key, out var expiresAtUtc))
            {
                if (expiresAtUtc > now)
                {
                    remainingCooldown = expiresAtUtc - now;
                    return true;
                }

                _cooldowns.Remove(key);
            }

            remainingCooldown = TimeSpan.Zero;
            return false;
        }
    }

    public void Record(string gateId, string plate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(plate);

        if (_options.CooldownDuration == TimeSpan.Zero)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var key = new GatePlateKey(gateId, plate);

        lock (_syncLock)
        {
            _cooldowns[key] = now + _options.CooldownDuration;
            MaybeAutoPurgeLocked(now);
        }
    }

    public bool TryAcquire(string gateId, string plate, out TimeSpan remainingCooldown)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(plate);

        if (_options.CooldownDuration == TimeSpan.Zero)
        {
            remainingCooldown = TimeSpan.Zero;
            return true;
        }

        var now = _timeProvider.GetUtcNow();
        var key = new GatePlateKey(gateId, plate);

        lock (_syncLock)
        {
            if (_cooldowns.TryGetValue(key, out var expiresAtUtc) && expiresAtUtc > now)
            {
                remainingCooldown = expiresAtUtc - now;
                return false;
            }

            _cooldowns[key] = now + _options.CooldownDuration;
            MaybeAutoPurgeLocked(now);
            remainingCooldown = TimeSpan.Zero;
            return true;
        }
    }

    public int PurgeExpired()
    {
        var now = _timeProvider.GetUtcNow();
        lock (_syncLock)
        {
            return PurgeExpiredLocked(now);
        }
    }

    public void Reset()
    {
        lock (_syncLock)
        {
            _cooldowns.Clear();
            _writesSincePurge = 0;
        }
    }

    private void MaybeAutoPurgeLocked(DateTimeOffset now)
    {
        if (++_writesSincePurge >= AutoPurgeWriteThreshold || _cooldowns.Count > _options.MaxTrackedEntries)
        {
            _writesSincePurge = 0;
            PurgeExpiredLocked(now);

            if (_cooldowns.Count > _options.MaxTrackedEntries)
            {
                GatePlateKey? earliestKey = null;
                var earliestExpiry = DateTimeOffset.MaxValue;
                foreach (var (key, expiresAtUtc) in _cooldowns)
                {
                    if (expiresAtUtc < earliestExpiry)
                    {
                        earliestExpiry = expiresAtUtc;
                        earliestKey = key;
                    }
                }

                if (earliestKey.HasValue)
                {
                    _cooldowns.Remove(earliestKey.Value);
                }
            }
        }
    }

    private int PurgeExpiredLocked(DateTimeOffset now)
    {
        if (_cooldowns.Count == 0)
        {
            return 0;
        }

        _expiredScratch.Clear();
        foreach (var (key, expiresAtUtc) in _cooldowns)
        {
            if (expiresAtUtc <= now)
            {
                _expiredScratch.Add(key);
            }
        }

        for (var i = 0; i < _expiredScratch.Count; i++)
        {
            _cooldowns.Remove(_expiredScratch[i]);
        }

        var removed = _expiredScratch.Count;
        _expiredScratch.Clear();
        return removed;
    }

    private readonly record struct GatePlateKey(string GateId, string Plate);

    private sealed class GatePlateKeyComparer : IEqualityComparer<GatePlateKey>
    {
        public static GatePlateKeyComparer Instance { get; } = new();

        public bool Equals(GatePlateKey x, GatePlateKey y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.GateId, y.GateId) &&
            StringComparer.Ordinal.Equals(x.Plate, y.Plate);

        public int GetHashCode(GatePlateKey obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.GateId),
                StringComparer.Ordinal.GetHashCode(obj.Plate));
    }
}
