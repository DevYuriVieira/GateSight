using GateSight.Application.Abstractions;
using GateSight.Edge.Api.Services;
using GateSight.Storage.Sqlite;

namespace GateSight.Edge.Api.Endpoints;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/health/live", () => Results.Ok(new { status = "live" }))
            .WithTags("Health");

        app.MapGet("/health/ready", async (
            EdgeReadinessState readinessState,
            IAnprEngine anprEngine,
            IPolicyCache policyCache,
            IEdgeStorage storage,
            CancellationToken cancellationToken) =>
        {
            if (!readinessState.IsReady || !anprEngine.IsWarmedUp)
            {
                return Results.Json(
                    new
                    {
                        status = "not_ready",
                        provider = anprEngine.ProviderName,
                        warmedUp = anprEngine.IsWarmedUp
                    },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            string journalMode;
            try
            {
                journalMode = storage is SqliteEdgeStore sqliteStore
                    ? await sqliteStore.GetJournalModeAsync(cancellationToken).ConfigureAwait(false)
                    : "unknown";
            }
            catch (Exception ex)
            {
                return Results.Json(
                    new { status = "unhealthy", error = ex.Message },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Ok(new
            {
                status = "ready",
                provider = anprEngine.ProviderName,
                warmedUp = anprEngine.IsWarmedUp,
                sqliteJournalMode = journalMode,
                policyCount = policyCache.Count
            });
        }).WithTags("Health");

        return app;
    }
}
