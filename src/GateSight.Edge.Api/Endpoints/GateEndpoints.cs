using System.Buffers;
using System.Text;
using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using GateSight.Domain.Decisions;
using GateSight.Domain.Plates;
using GateSight.Edge.Api.Services;
using GateSight.Edge.Api.Streaming;
using GateSight.Inference.Synthetic;

namespace GateSight.Edge.Api.Endpoints;

public sealed record SubmitFrameRequest(
    string? GateId,
    string? PlateHint,
    string? Rgb24Base64,
    int? Width,
    int? Height,
    bool InjectBlur = false,
    bool InjectOcrConfusion = false,
    bool IncludeImageDataUrl = true);

public sealed record SimulateVehicleRequest(
    string? GateId,
    string Plate,
    int FrameCount = 4,
    int InjectBlurryFrames = 0,
    bool InjectOcrConfusion = false,
    bool IncludeImageDataUrl = true);

public sealed record SimulateBurstRequest(
    string? GateId,
    int VehicleCount = 10,
    bool IncludeImageDataUrl = false);

public static class GateEndpoints
{
    private const int MaxFrameDimension = 4096;
    private const int MaxGateIdLength = 64;
    private const int MaxBase64PayloadLength = ((MaxFrameDimension * MaxFrameDimension * 3) + 2) / 3 * 4 + 64;

    public static IEndpointRouteBuilder MapGateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/gate").WithTags("Gate");

        group.MapPost("/frames", HandleSubmitFrameAsync).AddEndpointFilter<ApiKeyEndpointFilter>();
        group.MapPost("/frames/async", HandleEnqueueFrameAsync).AddEndpointFilter<ApiKeyEndpointFilter>();
        group.MapPost("/simulate/vehicle", HandleSimulateVehicleAsync).AddEndpointFilter<ApiKeyEndpointFilter>();
        group.MapPost("/simulate/burst", HandleSimulateBurstAsync).AddEndpointFilter<ApiKeyEndpointFilter>();
        group.MapGet("/state", HandleGetStateAsync).AddEndpointFilter<ReadApiKeyEndpointFilter>();
        group.MapGet("/passages", HandleGetPassagesAsync).AddEndpointFilter<ReadApiKeyEndpointFilter>();
        group.MapGet("/stream", HandleSseStreamAsync).AddEndpointFilter<ReadApiKeyEndpointFilter>();

        return app;
    }

    private static async Task<IResult> HandleSubmitFrameAsync(
        SubmitFrameRequest request,
        GateOrchestratorService orchestrator,
        SyntheticPlateFrameGenerator generator,
        TimeProvider timeProvider,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (!TryResolveGateId(request.GateId, out var gateId, out var gateError))
        {
            return Problem400(httpContext, gateError!);
        }

        if (!TryBuildFrameEnvelope(request, gateId, generator, timeProvider, out var frame, out var frameError))
        {
            return Problem400(httpContext, frameError!);
        }

        try
        {
            var outcome = await orchestrator.ProcessSingleFrameAsync(frame!, cancellationToken).ConfigureAwait(false);
            return Results.Ok(MapFrameResponse(outcome));
        }
        finally
        {
            frame!.ReleaseBuffer();
        }
    }

    private static IResult HandleEnqueueFrameAsync(
        SubmitFrameRequest request,
        FrameIngestionChannel channel,
        SyntheticPlateFrameGenerator generator,
        TimeProvider timeProvider,
        HttpContext httpContext)
    {
        if (!TryResolveGateId(request.GateId, out var gateId, out var gateError))
        {
            return Problem400(httpContext, gateError!);
        }

        if (!TryBuildFrameEnvelope(request, gateId, generator, timeProvider, out var frame, out var frameError))
        {
            return Problem400(httpContext, frameError!);
        }

        if (!channel.TryEnqueue(frame!))
        {
            frame!.ReleaseBuffer();
            return Results.Problem(
                title: "Ingestion Shutting Down",
                detail: "Frame ingestion channel is no longer accepting frames.",
                statusCode: StatusCodes.Status503ServiceUnavailable,
                type: "https://gatesight.edge/errors/channel-closed",
                extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
        }

        return Results.Accepted(value: new
        {
            status = "queued",
            gateId,
            droppedBackpressure = channel.DroppedBackpressureCount
        });
    }

    private static bool TryBuildFrameEnvelope(
        SubmitFrameRequest request,
        string gateId,
        SyntheticPlateFrameGenerator generator,
        TimeProvider timeProvider,
        out FrameEnvelope? frame,
        out string? error)
    {
        frame = null;
        error = null;

        if (!string.IsNullOrWhiteSpace(request.Rgb24Base64))
        {
            var width = request.Width ?? SyntheticPlateFrameGenerator.DefaultWidth;
            var height = request.Height ?? SyntheticPlateFrameGenerator.DefaultHeight;
            if (width <= 0 || height <= 0 || width > MaxFrameDimension || height > MaxFrameDimension)
            {
                error = $"Frame dimensions must be between 1x1 and {MaxFrameDimension}x{MaxFrameDimension}.";
                return false;
            }

            if (request.Rgb24Base64.Length > MaxBase64PayloadLength)
            {
                error = "Base64 frame payload exceeds maximum allowed size.";
                return false;
            }

            var requiredBytes = (long)width * height * 3L;
            var maxDecodedLength = (int)Math.Max(requiredBytes, (((long)request.Rgb24Base64.Length + 3L) / 4L) * 3L);
            var rented = ArrayPool<byte>.Shared.Rent(maxDecodedLength);

            if (!Convert.TryFromBase64Chars(request.Rgb24Base64.AsSpan(), rented, out var bytesWritten))
            {
                ArrayPool<byte>.Shared.Return(rented);
                error = "Invalid base64 payload in rgb24Base64.";
                return false;
            }

            if (bytesWritten < requiredBytes)
            {
                ArrayPool<byte>.Shared.Return(rented);
                error = $"RGB24 buffer size mismatch for dimensions {width}x{height}.";
                return false;
            }

            frame = new FrameEnvelope(
                gateId,
                rented,
                width,
                height,
                timeProvider.GetUtcNow(),
                SyntheticHintPlate: request.PlateHint,
                InjectBlur: request.InjectBlur,
                InjectOcrConfusion: request.InjectOcrConfusion,
                IsPooledBuffer: true);
            return true;
        }

        if (!string.IsNullOrWhiteSpace(request.PlateHint))
        {
            frame = generator.GenerateFrame(
                gateId,
                request.PlateHint,
                timeProvider.GetUtcNow(),
                injectBlur: request.InjectBlur,
                injectOcrConfusion: request.InjectOcrConfusion,
                includeImageDataUrl: request.IncludeImageDataUrl,
                rentFromPool: true);
            return true;
        }

        error = "Provide either rgb24Base64 or plateHint.";
        return false;
    }

    private static bool TryResolveGateId(string? rawGateId, out string gateId, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(rawGateId))
        {
            gateId = "GATE-N1";
            return true;
        }

        gateId = rawGateId.Trim();
        if (gateId.Length > MaxGateIdLength)
        {
            error = $"GateId cannot exceed {MaxGateIdLength} characters.";
            return false;
        }

        for (var i = 0; i < gateId.Length; i++)
        {
            var c = gateId[i];
            var isValidChar = char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':' or '.';
            if (!isValidChar)
            {
                error = "GateId may only contain ASCII letters, digits, '-', '_', ':', or '.'.";
                return false;
            }
        }

        return true;
    }

    private static async Task<IResult> HandleSimulateVehicleAsync(
        SimulateVehicleRequest request,
        GateOrchestratorService orchestrator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Plate))
        {
            return Problem400(httpContext, "Plate is required.");
        }

        if (request.FrameCount is < 1 or > 12)
        {
            return Problem400(httpContext, "FrameCount must be between 1 and 12.");
        }

        if (request.InjectBlurryFrames < 0 || request.InjectBlurryFrames >= request.FrameCount)
        {
            return Problem400(httpContext, "InjectBlurryFrames must be >= 0 and less than FrameCount.");
        }

        if (!TryResolveGateId(request.GateId, out var gateId, out var gateError))
        {
            return Problem400(httpContext, gateError!);
        }

        var outcomes = await orchestrator.SimulateVehicleAsync(
            gateId,
            request.Plate,
            request.FrameCount,
            request.InjectBlurryFrames,
            request.InjectOcrConfusion,
            request.IncludeImageDataUrl,
            cancellationToken).ConfigureAwait(false);

        var last = outcomes[^1];
        var decision = last.Decision;

        return Results.Ok(new
        {
            gateId,
            framesProcessed = outcomes.Count,
            consensusReached = last.Consensus.IsReached,
            plate = decision?.Plate ?? last.Normalization.NormalizedPlate ?? request.Plate,
            plateFormat = (decision?.PlateFormat ?? last.Normalization.Format).ToString(),
            decision = decision?.Outcome.ToString() ?? last.Consensus.Status.ToString(),
            reason = decision?.Reason.ToString(),
            barrierOpened = decision?.ShouldOpenBarrier ?? false,
            offlineQueued = last.OfflineMode && (decision?.ShouldEnqueueOutbox ?? false),
            confidence = Math.Round(decision?.Confidence ?? last.Normalization.AdjustedConfidence, 4),
            stageTimingsMs = new
            {
                preprocess = Math.Round(last.StageTimings.PreprocessMs, 3),
                detect = Math.Round(last.StageTimings.DetectMs, 3),
                ocr = Math.Round(last.StageTimings.OcrMs, 3),
                consensusAndDecision = Math.Round(last.StageTimings.ConsensusAndDecisionMs, 3),
                sqliteCommit = Math.Round(last.StageTimings.SqliteCommitMs, 3),
                total = Math.Round(last.StageTimings.TotalMs, 3)
            },
            passageId = decision is not null && decision.PassageId != Guid.Empty ? decision.PassageId : (Guid?)null
        });
    }

    private static async Task<IResult> HandleSimulateBurstAsync(
        SimulateBurstRequest request,
        GateOrchestratorService orchestrator,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (request.VehicleCount is < 1 or > 30)
        {
            return Problem400(httpContext, "VehicleCount must be between 1 and 30.");
        }

        if (!TryResolveGateId(request.GateId, out var gateId, out var gateError))
        {
            return Problem400(httpContext, gateError!);
        }

        (string Plate, int Blurry, bool Confusion)[] catalog =
        [
            ("ABC1D23", 1, true),
            ("VIP9Z99", 0, false),
            ("BAD0X99", 0, false),
            ("MRK4E12", 1, true),
            ("UNK7W45", 0, false),
            ("OLD1234", 0, true),
            ("BRA2E19", 1, false)
        ];

        var summary = new List<object>(request.VehicleCount);
        for (var i = 0; i < request.VehicleCount; i++)
        {
            var entry = catalog[i % catalog.Length];
            var plate = i < catalog.Length
                ? entry.Plate
                : $"TST{i / 10:D1}{(char)('A' + (i % 26))}{i % 100:D2}";

            var outcomes = await orchestrator.SimulateVehicleAsync(
                gateId,
                plate,
                frameCount: entry.Blurry > 0 ? 4 : 3,
                injectBlurryFrames: entry.Blurry,
                injectOcrConfusion: entry.Confusion,
                includeImageDataUrl: request.IncludeImageDataUrl,
                cancellationToken).ConfigureAwait(false);

            var last = outcomes[^1];
            summary.Add(new
            {
                plate = last.Decision?.Plate ?? plate,
                decision = last.Decision?.Outcome.ToString() ?? last.Consensus.Status.ToString(),
                totalLatencyMs = Math.Round(last.StageTimings.TotalMs, 3),
                offlineMode = last.OfflineMode
            });
        }

        return Results.Ok(new
        {
            gateId,
            vehiclesSimulated = summary.Count,
            results = summary
        });
    }

    private static async Task<IResult> HandleGetStateAsync(
        SimulatedBarrierActuator barrierActuator,
        IAnprEngine anprEngine,
        IPolicyCache policyCache,
        IEdgeStorage storage,
        NetworkFaultToggle networkToggle,
        OutboxSyncService syncService,
        PipelineMetrics metrics,
        CancellationToken cancellationToken)
    {
        var outboxCounts = await storage.GetOutboxCountsAsync(cancellationToken).ConfigureAwait(false);
        var recentPassages = await storage.GetRecentPassagesAsync(15, cancellationToken).ConfigureAwait(false);
        var barrier = barrierActuator.GetSnapshot();
        var metricsSnap = metrics.GetSnapshot();

        return Results.Ok(new
        {
            provider = anprEngine.ProviderName,
            warmedUp = anprEngine.IsWarmedUp,
            policyCount = policyCache.Count,
            offlineSimulated = networkToggle.IsOfflineSimulated,
            syncTarget = syncService.TargetName,
            barrier = new
            {
                state = barrier.State.ToString(),
                lastPlate = barrier.LastPlate,
                lastOutcome = barrier.LastOutcome?.ToString(),
                lastUpdatedUtc = barrier.LastUpdatedUtc
            },
            outbox = new
            {
                pending = outboxCounts.Pending,
                sent = outboxCounts.Sent,
                deadLetter = outboxCounts.DeadLetter
            },
            metrics = metricsSnap,
            recentPassages
        });
    }

    private static async Task<IResult> HandleGetPassagesAsync(
        int? limit,
        IEdgeStorage storage,
        CancellationToken cancellationToken)
    {
        var passages = await storage.GetRecentPassagesAsync(limit ?? 50, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new { count = passages.Count, items = passages });
    }

    private static async Task HandleSseStreamAsync(
        HttpContext httpContext,
        SseEventStreamHub sseHub,
        IEdgeStorage storage,
        NetworkFaultToggle networkToggle,
        OutboxSyncService syncService,
        PipelineMetrics metrics,
        CancellationToken cancellationToken)
    {
        httpContext.Response.Headers.CacheControl = "no-cache";
        httpContext.Response.Headers.Connection = "keep-alive";
        httpContext.Response.ContentType = "text/event-stream";

        var (subscriptionId, reader) = sseHub.Subscribe();
        try
        {
            var counts = await storage.GetOutboxCountsAsync(cancellationToken).ConfigureAwait(false);
            var snap = metrics.GetSnapshot();

            await WriteSseEventAsync(
                httpContext.Response,
                "sync.state",
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    offlineSimulated = networkToggle.IsOfflineSimulated,
                    pendingCount = counts.Pending,
                    sentCount = counts.Sent,
                    deadLetterCount = counts.DeadLetter,
                    targetMode = syncService.TargetName
                }),
                cancellationToken).ConfigureAwait(false);

            await WriteSseEventAsync(
                httpContext.Response,
                "metrics.tick",
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    p50Ms = snap.P50Ms,
                    p95Ms = snap.P95Ms,
                    p99Ms = snap.P99Ms,
                    stageAveragesMs = snap.StageAveragesMs,
                    framesProcessed = snap.FramesProcessed,
                    totalAllowed = snap.TotalAllowed,
                    totalDenied = snap.TotalDenied,
                    totalDebounced = snap.TotalDebounced,
                    totalCorrections = snap.TotalCorrections
                }),
                cancellationToken).ConfigureAwait(false);

            while (!cancellationToken.IsCancellationRequested)
            {
                using var keepaliveCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                keepaliveCts.CancelAfter(TimeSpan.FromSeconds(15));

                try
                {
                    if (await reader.WaitToReadAsync(keepaliveCts.Token).ConfigureAwait(false))
                    {
                        while (reader.TryRead(out var message))
                        {
                            await WriteSseEventAsync(
                                httpContext.Response,
                                message.EventName,
                                message.PayloadJson,
                                cancellationToken).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        break;
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    await httpContext.Response.WriteAsync(": keepalive\n\n", cancellationToken).ConfigureAwait(false);
                    await httpContext.Response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            sseHub.Unsubscribe(subscriptionId);
        }
    }

    private static async Task WriteSseEventAsync(
        HttpResponse response,
        string eventName,
        string payloadJson,
        CancellationToken cancellationToken)
    {
        var frame = $"event: {eventName}\ndata: {payloadJson}\n\n";
        await response.WriteAsync(frame, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static object MapFrameResponse(FrameProcessingOutcome outcome) => new
    {
        gateId = outcome.GateId,
        frameIndex = outcome.FrameIndex,
        plateDetected = outcome.Inference.PlateDetected,
        rawOcr = outcome.Inference.RawOcrText,
        normalizedPlate = outcome.Normalization.NormalizedPlate,
        plateFormat = outcome.Normalization.Format.ToString(),
        correctionCount = outcome.Normalization.CorrectionCount,
        consensusStatus = outcome.Consensus.Status.ToString(),
        decision = outcome.Decision?.Outcome.ToString(),
        barrierOpened = outcome.Decision?.ShouldOpenBarrier ?? false,
        offlineMode = outcome.OfflineMode,
        stageTimingsMs = new
        {
            preprocess = Math.Round(outcome.StageTimings.PreprocessMs, 3),
            detect = Math.Round(outcome.StageTimings.DetectMs, 3),
            ocr = Math.Round(outcome.StageTimings.OcrMs, 3),
            consensusAndDecision = Math.Round(outcome.StageTimings.ConsensusAndDecisionMs, 3),
            sqliteCommit = Math.Round(outcome.StageTimings.SqliteCommitMs, 3),
            total = Math.Round(outcome.StageTimings.TotalMs, 3)
        }
    };

    private static IResult Problem400(HttpContext httpContext, string detail) =>
        Results.Problem(
            title: "Invalid Request",
            detail: detail,
            statusCode: StatusCodes.Status400BadRequest,
            type: "https://gatesight.edge/errors/invalid-request",
            extensions: new Dictionary<string, object?> { ["traceId"] = httpContext.TraceIdentifier });
}
