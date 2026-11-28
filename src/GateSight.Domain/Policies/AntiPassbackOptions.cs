namespace GateSight.Domain.Policies;

public sealed record AntiPassbackOptions
{
    public TimeSpan CooldownDuration { get; init; } = TimeSpan.FromSeconds(15);
    public int MaxTrackedEntries { get; init; } = 4096;

    public void Validate()
    {
        if (CooldownDuration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(CooldownDuration), "CooldownDuration cannot be negative.");
        }

        if (MaxTrackedEntries < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxTrackedEntries), "MaxTrackedEntries must be at least 1.");
        }
    }
}
