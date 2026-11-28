using GateSight.Application.Abstractions;
using GateSight.Application.Sync;
using GateSight.Edge.Api.Services;

namespace GateSight.Edge.Api.Endpoints;

public sealed record NetworkModeRequest(bool Offline);

public static class SyncEndpoints
{
    public static IEndpointRouteBuilder MapSyncEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/sync").WithTags("Sync");

        group.MapPost("/network-mode", async (
            NetworkModeRequest request,
            NetworkFaultToggle networkToggle,
            OutboxSyncService syncService,
            GateOrchestratorService orchestrator,
            CancellationToken cancellationToken) =>
        {
            networkToggle.SetOffline(request.Offline);

            var rearmed = 0;
            if (!request.Offline)
            {
                rearmed = await syncService.TriggerImmediateDrainAsync(cancellationToken).ConfigureAwait(false);
            }

            await orchestrator.PublishSyncStateAsync(cancellationToken).ConfigureAwait(false);

            return Results.Ok(new
            {
                offlineSimulated = networkToggle.IsOfflineSimulated,
                rearmedPendingEvents = rearmed
            });
        }).AddEndpointFilter<ApiKeyEndpointFilter>();

        group.MapGet("/outbox", async (
            int? limit,
            IEdgeStorage storage,
            NetworkFaultToggle networkToggle,
            OutboxSyncService syncService,
            CancellationToken cancellationToken) =>
        {
            var counts = await storage.GetOutboxCountsAsync(cancellationToken).ConfigureAwait(false);
            var items = await storage.GetRecentOutboxMessagesAsync(limit ?? 50, cancellationToken).ConfigureAwait(false);

            return Results.Ok(new
            {
                offlineSimulated = networkToggle.IsOfflineSimulated,
                targetMode = syncService.TargetName,
                pending = counts.Pending,
                sent = counts.Sent,
                deadLetter = counts.DeadLetter,
                items
            });
        }).AddEndpointFilter<ReadApiKeyEndpointFilter>();

        group.MapPost("/drain", async (
            OutboxSyncService syncService,
            CancellationToken cancellationToken) =>
        {
            var rearmed = await syncService.TriggerImmediateDrainAsync(cancellationToken).ConfigureAwait(false);
            return Results.Accepted(value: new { status = "drain_triggered", rearmedPendingEvents = rearmed });
        }).AddEndpointFilter<ApiKeyEndpointFilter>();

        group.MapPost("/dead-letter/replay", async (
            IEdgeStorage storage,
            OutboxSyncService syncService,
            GateOrchestratorService orchestrator,
            TimeProvider timeProvider,
            CancellationToken cancellationToken) =>
        {
            var replayed = await storage.ReplayDeadLettersAsync(timeProvider.GetUtcNow(), cancellationToken)
                .ConfigureAwait(false);

            if (replayed > 0)
            {
                syncService.NotifyPendingWork();
            }

            await orchestrator.PublishSyncStateAsync(cancellationToken).ConfigureAwait(false);
            return Results.Ok(new { replayedCount = replayed });
        }).AddEndpointFilter<ApiKeyEndpointFilter>();

        return app;
    }
}
