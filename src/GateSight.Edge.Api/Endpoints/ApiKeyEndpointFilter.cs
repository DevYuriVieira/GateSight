using System.Security.Cryptography;
using System.Text;

namespace GateSight.Edge.Api.Endpoints;

public sealed record SecurityOptions
{
    public string? ApiKey { get; init; }
    public bool ProtectReadEndpoints { get; init; }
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
            return UnauthorizedResult(httpContext);
        }

        return next(context);
    }

    internal static ValueTask<object?> UnauthorizedResult(HttpContext httpContext) =>
        ValueTask.FromResult<object?>(Results.Problem(
            title: "Unauthorized",
            detail: "Missing or invalid X-Api-Key credentials.",
            statusCode: StatusCodes.Status401Unauthorized,
            type: "https://gatesight.edge/errors/unauthorized",
            extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier }));

    internal static bool FixedTimeEquals(string a, string b)
    {
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return bytesA.Length == bytesB.Length && CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }
}

public sealed class ReadApiKeyEndpointFilter : IEndpointFilter
{
    private readonly SecurityOptions _options;

    public ReadApiKeyEndpointFilter(SecurityOptions options) => _options = options;

    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (!_options.ProtectReadEndpoints || string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return next(context);
        }

        var httpContext = context.HttpContext;
        if (httpContext.Request.Headers.TryGetValue("X-Api-Key", out var headerKey) &&
            ApiKeyEndpointFilter.FixedTimeEquals(headerKey.ToString(), _options.ApiKey))
        {
            return next(context);
        }

        // Browser EventSource cannot attach custom headers; allow query token exclusively on the SSE stream path.
        if (httpContext.Request.Path.Equals("/api/gate/stream", StringComparison.OrdinalIgnoreCase) &&
            httpContext.Request.Query.TryGetValue("api_key", out var queryKey) &&
            ApiKeyEndpointFilter.FixedTimeEquals(queryKey.ToString(), _options.ApiKey))
        {
            return next(context);
        }

        return ApiKeyEndpointFilter.UnauthorizedResult(httpContext);
    }
}
