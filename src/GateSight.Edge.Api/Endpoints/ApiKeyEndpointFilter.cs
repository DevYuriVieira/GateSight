using System.Security.Cryptography;
using System.Text;

namespace GateSight.Edge.Api.Endpoints;

public sealed record SecurityOptions
{
    public string? ApiKey { get; init; }
}

public sealed class ApiKeyEndpointFilter : IEndpointFilter
{
    private readonly SecurityOptions _options;

    public ApiKeyEndpointFilter(SecurityOptions options) => _options = options;

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return next(context);
        }

        var httpContext = context.HttpContext;
        if (!httpContext.Request.Headers.TryGetValue("X-Api-Key", out var provided) ||
            !FixedTimeEquals(provided.ToString(), _options.ApiKey))
        {
            return ValueTask.FromResult<object?>(Results.Problem(
                title: "Unauthorized",
                detail: "Missing or invalid X-Api-Key header.",
                statusCode: StatusCodes.Status401Unauthorized,
                type: "https://gatesight.edge/errors/unauthorized",
                extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier }));
        }

        return next(context);
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return bytesA.Length == bytesB.Length && CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }
}
