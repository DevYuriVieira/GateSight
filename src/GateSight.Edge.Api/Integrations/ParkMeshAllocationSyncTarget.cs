using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GateSight.Application.Abstractions;
using GateSight.Domain.Events;

namespace GateSight.Edge.Api.Integrations;

public sealed record ParkMeshSyncOptions
{
    public string BaseUrl { get; init; } = "http://localhost:5150";
    public string TenantId { get; init; } = "shopping-norte";
    public string? ApiKey { get; init; }
    public int DefaultLeaseSeconds { get; init; } = 90;
    public int TimeoutMs { get; init; } = 2000;
}

public sealed class ParkMeshAllocationSyncTarget : ISyncTarget
{
    public const string HttpClientName = "ParkMesh";
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient? _httpClient;
    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly ParkMeshSyncOptions _options;

    public ParkMeshAllocationSyncTarget(HttpClient httpClient, ParkMeshSyncOptions options)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public ParkMeshAllocationSyncTarget(IHttpClientFactory httpClientFactory, ParkMeshSyncOptions options)
    {
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    public string TargetName => "ParkMesh";

    public async Task<SyncDispatchResult> SendAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        if (!string.Equals(message.EventType, "VehicleAdmitted", StringComparison.OrdinalIgnoreCase))
        {
            // Denied events are audited locally in GateSight SQLite WAL without allocating a ParkMesh bay.
            return new SyncDispatchResult(true);
        }

        VehicleAdmittedEvent? admitted;
        try
        {
            admitted = JsonSerializer.Deserialize<VehicleAdmittedEvent>(message.PayloadJson, SerializerOptions);
        }
        catch (JsonException ex)
        {
            return new SyncDispatchResult(false, $"Invalid VehicleAdmitted payload: {ex.Message}", IsRetryable: false);
        }

        if (admitted is null)
        {
            return new SyncDispatchResult(false, "VehicleAdmitted payload deserialized to null.", IsRetryable: false);
        }

        var shortId = admitted.EventId.ToString("N")[..8];
        var requestBody = new
        {
            gateId = admitted.GateId,
            vehicleSessionId = $"GS-{admitted.Plate}-{shortId}",
            vehicleType = admitted.VehicleType,
            leaseSeconds = _options.DefaultLeaseSeconds
        };

        var endpoint = $"{_options.BaseUrl.TrimEnd('/')}/api/parking/allocations";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(requestBody, options: SerializerOptions)
        };

        request.Headers.TryAddWithoutValidation("X-Tenant-Id", _options.TenantId);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", message.IdempotencyKey);
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            request.Headers.TryAddWithoutValidation("X-Api-Key", _options.ApiKey);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(200, _options.TimeoutMs));

        try
        {
            var httpClient = _httpClient ?? _httpClientFactory!.CreateClient(HttpClientName);
            using var response = await httpClient.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);

            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Conflict)
            {
                return new SyncDispatchResult(true);
            }

            var statusCode = (int)response.StatusCode;
            var isRetryable = statusCode >= 500 ||
                              response.StatusCode == HttpStatusCode.RequestTimeout ||
                              response.StatusCode == HttpStatusCode.TooManyRequests;

            return new SyncDispatchResult(false, $"ParkMesh returned HTTP {statusCode}.", isRetryable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new SyncDispatchResult(false, $"ParkMesh request timed out after {_options.TimeoutMs}ms.", IsRetryable: true);
        }
        catch (HttpRequestException ex)
        {
            return new SyncDispatchResult(false, $"ParkMesh network error: {ex.Message}", IsRetryable: true);
        }
    }
}
