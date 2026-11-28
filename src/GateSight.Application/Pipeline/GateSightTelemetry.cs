using System.Diagnostics;

namespace GateSight.Application.Pipeline;

public static class GateSightTelemetry
{
    public const string ActivitySourceName = "GateSight.Pipeline";

    public static ActivitySource ActivitySource { get; } = new(ActivitySourceName, "1.0.0");
}
