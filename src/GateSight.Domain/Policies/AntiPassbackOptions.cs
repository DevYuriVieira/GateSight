namespace GateSight.Domain.Policies;

public sealed record AntiPassbackOptions
{
    public TimeSpan CooldownDuration { get; init; } = TimeSpan.FromSeconds(15);

    public void Validate()
    {
        if (CooldownDuration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(CooldownDuration), "CooldownDuration cannot be negative.");
        }
    }
}
