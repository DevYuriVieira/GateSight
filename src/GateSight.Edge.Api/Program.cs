using System.Threading.RateLimiting;
using GateSight.Application.Abstractions;
using GateSight.Application.Pipeline;
using GateSight.Application.Sync;
using GateSight.Domain.Consensus;
using GateSight.Domain.Decisions;
using GateSight.Domain.Policies;
using GateSight.Edge.Api.Endpoints;
using GateSight.Edge.Api.Integrations;
using GateSight.Edge.Api.Services;
using GateSight.Edge.Api.Streaming;
using GateSight.Edge.Api.Workers;
using GateSight.Inference.Onnx;
using GateSight.Inference.Synthetic;
using GateSight.Storage.Cache;
using GateSight.Storage.Sqlite;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.FileProviders;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 16 * 1024 * 1024;
});

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = ctx =>
    {
        ctx.ProblemDetails.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;
    };
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (ctx, cancellationToken) =>
    {
        ctx.HttpContext.Response.Headers.RetryAfter = "1";
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too Many Requests",
            Type = "https://gatesight.edge/errors/rate-limit-exceeded",
            Detail = "Edge API rate limit exceeded."
        };
        problem.Extensions["traceId"] = ctx.HttpContext.TraceIdentifier;

        ctx.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        await ctx.HttpContext.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json",
            cancellationToken: cancellationToken).ConfigureAwait(false);
    };

    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
    {
        var path = httpContext.Request.Path;
        if (path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("/metrics", StringComparison.OrdinalIgnoreCase))
        {
            return RateLimitPartition.GetNoLimiter("infra");
        }

        var security = httpContext.RequestServices.GetRequiredService<SecurityOptions>();
        if (security.RateLimitPermitLimit <= 0)
        {
            return RateLimitPartition.GetNoLimiter("disabled");
        }

        return RateLimitPartition.GetTokenBucketLimiter(
            "edge-global",
            _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = security.RateLimitPermitLimit,
                TokensPerPeriod = security.RateLimitPermitLimit,
                ReplenishmentPeriod = TimeSpan.FromSeconds(Math.Max(1, security.RateLimitWindowSeconds)),
                QueueLimit = 0,
                AutoReplenishment = true
            });
    });
});

builder.Services.AddOpenApi();
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics =>
    {
        metrics.AddMeter(PipelineMetrics.MeterName);
        metrics.AddPrometheusExporter();
    })
    .WithTracing(tracing =>
    {
        tracing.AddSource(GateSightTelemetry.ActivitySourceName);
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT")))
        {
            tracing.AddOtlpExporter();
        }
    });

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IConfiguration>().GetSection("Storage").Get<SqliteStorageOptions>() ?? new SqliteStorageOptions());
builder.Services.AddSingleton(sp => new EdgeBootstrapOptions
{
    SeedDemoPolicies = sp.GetRequiredService<IConfiguration>().GetValue("Storage:SeedDemoPolicies", true)
});
builder.Services.AddSingleton(sp => new OutboxSyncOptions
{
    BatchSize = sp.GetRequiredService<IConfiguration>().GetValue("Sync:BatchSize", 20),
    PollInterval = TimeSpan.FromMilliseconds(sp.GetRequiredService<IConfiguration>().GetValue("Sync:PollIntervalMs", 1000))
});
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IConfiguration>().GetSection("Security").Get<SecurityOptions>() ?? new SecurityOptions());
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IConfiguration>().GetSection("Sync:ParkMesh").Get<ParkMeshSyncOptions>() ?? new ParkMeshSyncOptions());
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IConfiguration>().GetSection("Retention").Get<RetentionOptions>() ?? new RetentionOptions());
builder.Services.AddSingleton<EdgeReadinessState>();

builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<SqliteEdgeStore>();
builder.Services.AddSingleton<IEdgeStorage>(sp => sp.GetRequiredService<SqliteEdgeStore>());

builder.Services.AddSingleton<FrozenPolicyCache>();
builder.Services.AddSingleton<IPolicyCache>(sp => sp.GetRequiredService<FrozenPolicyCache>());
builder.Services.AddSingleton<IPolicyLookup>(sp => sp.GetRequiredService<FrozenPolicyCache>());
builder.Services.AddSingleton<PolicySyncGate>();

builder.Services.AddSingleton(sp =>
{
    var cooldownSeconds = sp.GetRequiredService<IConfiguration>().GetValue("Gate:AntiPassbackCooldownSeconds", 15);
    return new AntiPassbackGuard(
        new AntiPassbackOptions { CooldownDuration = TimeSpan.FromSeconds(Math.Max(0, cooldownSeconds)) },
        sp.GetRequiredService<TimeProvider>());
});

builder.Services.AddSingleton(sp =>
{
    var consensusOptions = sp.GetRequiredService<IConfiguration>().GetSection("Consensus").Get<ConsensusOptions>()
                           ?? new ConsensusOptions();
    return new MultiFrameConsensusAggregator(consensusOptions, sp.GetRequiredService<TimeProvider>());
});

builder.Services.AddSingleton(sp =>
{
    var modeText = sp.GetRequiredService<IConfiguration>().GetValue("Gate:Mode", nameof(GateMode.StrictWhitelistOnly));
    var gateMode = Enum.TryParse<GateMode>(modeText, ignoreCase: true, out var parsed)
        ? parsed
        : GateMode.StrictWhitelistOnly;

    return new GateDecisionEngine(
        sp.GetRequiredService<IPolicyLookup>(),
        sp.GetRequiredService<AntiPassbackGuard>(),
        new GateDecisionOptions { Mode = gateMode },
        sp.GetRequiredService<TimeProvider>());
});

builder.Services.AddSingleton<SyntheticPlateFrameGenerator>();
builder.Services.AddSingleton<IAnprEngine>(sp =>
{
    var inferenceOptions = sp.GetRequiredService<IConfiguration>().GetSection("Inference").Get<OnnxInferenceOptions>()
                           ?? new OnnxInferenceOptions();
    var useOnnx = string.Equals(inferenceOptions.Provider, "Onnx", StringComparison.OrdinalIgnoreCase) ||
                  (string.Equals(inferenceOptions.Provider, "Auto", StringComparison.OrdinalIgnoreCase) &&
                   inferenceOptions.HasLocalModels);

    return useOnnx ? new OnnxAnprEngine(inferenceOptions) : new DeterministicAnprEngine();
});

builder.Services.AddSingleton<NetworkFaultToggle>();
builder.Services.AddSingleton(_ => new SyncRetryPolicy());
builder.Services.AddSingleton<PipelineMetrics>();
builder.Services.AddSingleton<SseEventStreamHub>();
builder.Services.AddSingleton<SimulatedBarrierActuator>();
builder.Services.AddSingleton<IBarrierActuator>(sp => sp.GetRequiredService<SimulatedBarrierActuator>());
builder.Services.AddSingleton(sp =>
    new FrameIngestionChannel(
        capacity: sp.GetRequiredService<IConfiguration>().GetValue("Pipeline:ChannelCapacity", 16),
        metrics: sp.GetRequiredService<PipelineMetrics>()));

builder.Services.AddHttpClient(ParkMeshAllocationSyncTarget.HttpClientName);
builder.Services.AddSingleton<LocalSinkTarget>();
builder.Services.AddSingleton<ISyncTarget>(sp =>
{
    var targetMode = sp.GetRequiredService<IConfiguration>().GetValue("Sync:Target", "LocalSink");
    return string.Equals(targetMode, "ParkMesh", StringComparison.OrdinalIgnoreCase)
        ? new ParkMeshAllocationSyncTarget(
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<ParkMeshSyncOptions>())
        : sp.GetRequiredService<LocalSinkTarget>();
});

builder.Services.AddSingleton<OutboxSyncService>(sp => new OutboxSyncService(
    sp.GetRequiredService<IEdgeStorage>(),
    sp.GetRequiredService<ISyncTarget>(),
    sp.GetRequiredService<NetworkFaultToggle>(),
    sp.GetRequiredService<SyncRetryPolicy>(),
    sp.GetRequiredService<ILogger<OutboxSyncService>>(),
    sp.GetRequiredService<OutboxSyncOptions>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<PipelineMetrics>()));

builder.Services.AddSingleton<GateProcessingPipeline>(sp => new GateProcessingPipeline(
    sp.GetRequiredService<IAnprEngine>(),
    sp.GetRequiredService<MultiFrameConsensusAggregator>(),
    sp.GetRequiredService<GateDecisionEngine>(),
    sp.GetRequiredService<IEdgeStorage>(),
    sp.GetRequiredService<NetworkFaultToggle>(),
    sp.GetRequiredService<IBarrierActuator>(),
    sp.GetRequiredService<OutboxSyncService>(),
    sp.GetRequiredService<TimeProvider>(),
    requireAuditBeforeOpen: sp.GetRequiredService<IConfiguration>().GetValue("Gate:RequireAuditBeforeOpen", false)));

builder.Services.AddSingleton<GateOrchestratorService>();

builder.Services.AddHostedService<EdgeBootstrapHostedService>();
builder.Services.AddHostedService<FrameConsumerWorker>();
builder.Services.AddHostedService<OutboxSyncWorker>();
builder.Services.AddHostedService<EdgeRetentionWorker>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

var webDirectory = ResolveWebDirectory(app.Environment.ContentRootPath);
if (webDirectory is not null)
{
    var fileProvider = new PhysicalFileProvider(webDirectory);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });
}

app.UseRateLimiter();

app.Use(async (context, next) =>
{
    if (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method))
    {
        var security = context.RequestServices.GetRequiredService<SecurityOptions>();
        var path = context.Request.Path;
        var maxBytes = path.StartsWithSegments("/api/gate/frames", StringComparison.OrdinalIgnoreCase)
            ? security.FrameMaxRequestBodyBytes
            : path.Equals("/api/policies/bulk", StringComparison.OrdinalIgnoreCase)
                ? security.BulkPolicyMaxRequestBodyBytes
                : security.DefaultMaxRequestBodyBytes;

        var bodyLimitFeature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimitFeature is { IsReadOnly: false })
        {
            bodyLimitFeature.MaxRequestBodySize = maxBytes;
        }

        if (context.Request.ContentLength > maxBytes)
        {
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status413PayloadTooLarge,
                Title = "Payload Too Large",
                Type = "https://gatesight.edge/errors/payload-too-large",
                Detail = $"Request body exceeds the {maxBytes} byte limit for '{path}'."
            };
            problem.Extensions["traceId"] = context.TraceIdentifier;

            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.Response.WriteAsJsonAsync(
                problem,
                options: null,
                contentType: "application/problem+json",
                cancellationToken: context.RequestAborted).ConfigureAwait(false);
            return;
        }
    }

    await next().ConfigureAwait(false);
});

app.MapOpenApi("/openapi/v1.json");
app.MapPrometheusScrapingEndpoint("/metrics");
app.MapHealthEndpoints();
app.MapGateEndpoints();
app.MapPolicyEndpoints();
app.MapSyncEndpoints();

app.Run();

static string? ResolveWebDirectory(string contentRootPath)
{
    string[] candidates =
    [
        Path.Combine(contentRootPath, "web"),
        Path.GetFullPath(Path.Combine(contentRootPath, "..", "..", "web")),
        Path.Combine(Directory.GetCurrentDirectory(), "web")
    ];

    return candidates.FirstOrDefault(Directory.Exists);
}

public partial class Program;
