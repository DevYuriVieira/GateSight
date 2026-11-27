namespace GateSight.Domain.Decisions;

public enum DecisionOutcome
{
    Allow = 0,
    DenyBlacklisted = 1,
    DenyUnknown = 2,
    DebounceIgnored = 3,
    LowConfidenceHold = 4
}

public enum DecisionReason
{
    AuthorizedPolicy = 0,
    VipPolicy = 1,
    OpenVisitorMode = 2,
    BlacklistedPolicy = 3,
    PolicyExpired = 4,
    UnknownPlateStrictMode = 5,
    AntiPassbackCooldown = 6,
    LowConfidence = 7
}

public enum BarrierState
{
    Closed = 0,
    Open = 1,
    Denied = 2
}
