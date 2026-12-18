using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using SafeZoneVision.API.Options;
using SafeZoneVision.Application.Contracts.DangerZones;

namespace SafeZoneVision.API.Services;

public sealed record CameraStreamStatusDto(
    Guid CameraId,
    bool AiServiceReachable,
    bool WorkerRegistered,
    bool Running,
    string ConnectionState,
    int ReconnectAttempts,
    int FramesProcessed,
    int EventsGenerated,
    int EventsDelivered,
    int EventsPending,
    int EventsPermanentlyRejected,
    int ActiveZones,
    string? LastError);

public sealed record AiZoneSyncResultDto(
    Guid CameraId,
    string Status,
    bool Synced,
    bool WorkerRunning,
    int ActiveZoneCount,
    string Message);

public interface IAiServiceGateway
{
    Task<CameraStreamStatusDto> GetCameraStatusAsync(Guid cameraId, CancellationToken cancellationToken = default);

    Task<HttpResponseMessage> OpenMjpegStreamAsync(Guid cameraId, CancellationToken cancellationToken = default);

    Task<AiZoneSyncResultDto> SyncCameraZonesAsync(
        Guid cameraId,
        IReadOnlyList<DangerZoneDto> activeZones,
        CancellationToken cancellationToken = default);

    Task<HttpResponseMessage> AnalyzeImageAsync(
        byte[] imageBytes,
        string fileName,
        string contentType,
        IReadOnlyList<DangerZoneDto> activeZones,
        CancellationToken cancellationToken = default);
}

public sealed class AiServiceGateway : IAiServiceGateway
{
    public const string StreamHttpClientName = "AiServiceStream";

    private const string StreamTokenHeaderName = "X-Stream-Token";
    private const string DefaultBaseUrl = "http://127.0.0.1:8001";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AiServiceOptions _options;
    private readonly ILogger<AiServiceGateway> _logger;

    public AiServiceGateway(
        HttpClient httpClient,
        IHttpClientFactory httpClientFactory,
        IOptions<AiServiceOptions> options,
        ILogger<AiServiceGateway> logger)
    {
        _httpClient = httpClient;
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<CameraStreamStatusDto> GetCameraStatusAsync(
        Guid cameraId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildEndpointUri("/cameras"));
            AttachStreamToken(request);

            using HttpResponseMessage response = await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "AI service returned status code {StatusCode} while querying camera status for {CameraId}.",
                    (int)response.StatusCode,
                    cameraId);

                return CreateUnreachableStatus(cameraId);
            }

            List<AiCameraStatusPayload>? cameras = await response.Content.ReadFromJsonAsync<List<AiCameraStatusPayload>>(
                JsonOptions,
                cancellationToken);

            AiCameraStatusPayload? match = cameras?.FirstOrDefault(c => c.CameraId == cameraId);
            if (match is null)
            {
                return new CameraStreamStatusDto(
                    CameraId: cameraId,
                    AiServiceReachable: true,
                    WorkerRegistered: false,
                    Running: false,
                    ConnectionState: "stopped",
                    ReconnectAttempts: 0,
                    FramesProcessed: 0,
                    EventsGenerated: 0,
                    EventsDelivered: 0,
                    EventsPending: 0,
                    EventsPermanentlyRejected: 0,
                    ActiveZones: 0,
                    LastError: null);
            }

            return new CameraStreamStatusDto(
                CameraId: cameraId,
                AiServiceReachable: true,
                WorkerRegistered: true,
                Running: match.Running,
                ConnectionState: string.IsNullOrWhiteSpace(match.ConnectionState) ? "idle" : match.ConnectionState,
                ReconnectAttempts: match.ReconnectAttempts,
                FramesProcessed: match.FramesProcessed,
                EventsGenerated: match.EventsGenerated,
                EventsDelivered: match.EventsDelivered,
                EventsPending: match.EventsPending,
                EventsPermanentlyRejected: match.EventsPermanentlyRejected,
                ActiveZones: match.ActiveZones,
                LastError: match.LastError);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "AI service status query failed for camera {CameraId} ({ExceptionType}).",
                cameraId,
                ex.GetType().Name);

            return CreateUnreachableStatus(cameraId);
        }
    }

    public Task<HttpResponseMessage> OpenMjpegStreamAsync(
        Guid cameraId,
        CancellationToken cancellationToken = default)
    {
        HttpClient streamClient = _httpClientFactory.CreateClient(StreamHttpClientName);
        var request = new HttpRequestMessage(HttpMethod.Get, BuildEndpointUri($"/streams/{cameraId}/mjpeg"));
        AttachStreamToken(request);

        return streamClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    public async Task<AiZoneSyncResultDto> SyncCameraZonesAsync(
        Guid cameraId,
        IReadOnlyList<DangerZoneDto> activeZones,
        CancellationToken cancellationToken = default)
    {
        List<AiDangerZonePayload> payload = activeZones
            .Select(zone => new AiDangerZonePayload(
                Id: zone.Id,
                Name: zone.Name,
                IsActive: zone.IsActive,
                Polygon: zone.Polygon
                    .Select(point => new AiPolygonPointPayload(point.X, point.Y))
                    .ToList()))
            .ToList();

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, BuildEndpointUri($"/cameras/{cameraId}/zones"))
            {
                Content = JsonContent.Create(payload, options: JsonOptions)
            };
            AttachStreamToken(request);

            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                return new AiZoneSyncResultDto(
                    CameraId: cameraId,
                    Status: "synced",
                    Synced: true,
                    WorkerRunning: true,
                    ActiveZoneCount: activeZones.Count,
                    Message: "Bölgeler çalışan AI kamerasına uygulandı.");
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new AiZoneSyncResultDto(
                    CameraId: cameraId,
                    Status: "not_running",
                    Synced: false,
                    WorkerRunning: false,
                    ActiveZoneCount: activeZones.Count,
                    Message: "AI kamera işleyicisi şu an çalışmıyor; başlatıldığında güncel bölgeler uygulanacak.");
            }

            _logger.LogWarning(
                "AI service zone sync for camera {CameraId} returned status code {StatusCode}.",
                cameraId,
                (int)response.StatusCode);

            return CreateFailedSyncResult(cameraId, activeZones.Count);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "AI service zone sync failed for camera {CameraId} ({ExceptionType}).",
                cameraId,
                ex.GetType().Name);

            return CreateFailedSyncResult(cameraId, activeZones.Count);
        }
    }

    public async Task<HttpResponseMessage> AnalyzeImageAsync(
        byte[] imageBytes,
        string fileName,
        string contentType,
        IReadOnlyList<DangerZoneDto> activeZones,
        CancellationToken cancellationToken = default)
    {
        List<AiDangerZonePayload> zonePayloads = activeZones
            .Where(zone => zone.IsActive)
            .Select(zone => new AiDangerZonePayload(
                Id: zone.Id,
                Name: zone.Name,
                IsActive: zone.IsActive,
                Polygon: zone.Polygon
                    .Select(point => new AiPolygonPointPayload(point.X, point.Y))
                    .ToList()))
            .ToList();

        string zonesJson = JsonSerializer.Serialize(zonePayloads, JsonOptions);

        var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(imageBytes);
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        form.Add(fileContent, "image", string.IsNullOrWhiteSpace(fileName) ? "upload.jpg" : fileName);
        form.Add(new StringContent(zonesJson), "zones_json");

        using var request = new HttpRequestMessage(HttpMethod.Post, BuildEndpointUri("/analyze/image"))
        {
            Content = form
        };
        AttachStreamToken(request);

        return await _httpClient.SendAsync(request, cancellationToken);
    }

    private Uri BuildEndpointUri(string relativePath)
    {
        string baseUrl = string.IsNullOrWhiteSpace(_options.BaseUrl)
            ? DefaultBaseUrl
            : _options.BaseUrl.Trim().TrimEnd('/');

        return new Uri($"{baseUrl}{relativePath}", UriKind.Absolute);
    }

    private void AttachStreamToken(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_options.StreamApiToken))
        {
            request.Headers.TryAddWithoutValidation(StreamTokenHeaderName, _options.StreamApiToken.Trim());
        }
    }

    private static CameraStreamStatusDto CreateUnreachableStatus(Guid cameraId)
    {
        return new CameraStreamStatusDto(
            CameraId: cameraId,
            AiServiceReachable: false,
            WorkerRegistered: false,
            Running: false,
            ConnectionState: "disconnected",
            ReconnectAttempts: 0,
            FramesProcessed: 0,
            EventsGenerated: 0,
            EventsDelivered: 0,
            EventsPending: 0,
            EventsPermanentlyRejected: 0,
            ActiveZones: 0,
            LastError: "AI servisi erişilemiyor.");
    }

    private static AiZoneSyncResultDto CreateFailedSyncResult(Guid cameraId, int activeZoneCount)
    {
        return new AiZoneSyncResultDto(
            CameraId: cameraId,
            Status: "failed",
            Synced: false,
            WorkerRunning: false,
            ActiveZoneCount: activeZoneCount,
            Message: "AI servisine bölge eşitlemesi başarısız oldu.");
    }

    private sealed class AiCameraStatusPayload
    {
        [JsonPropertyName("camera_id")]
        public Guid CameraId { get; set; }

        [JsonPropertyName("running")]
        public bool Running { get; set; }

        [JsonPropertyName("connection_state")]
        public string? ConnectionState { get; set; }

        [JsonPropertyName("reconnect_attempts")]
        public int ReconnectAttempts { get; set; }

        [JsonPropertyName("frames_processed")]
        public int FramesProcessed { get; set; }

        [JsonPropertyName("events_generated")]
        public int EventsGenerated { get; set; }

        [JsonPropertyName("events_delivered")]
        public int EventsDelivered { get; set; }

        [JsonPropertyName("events_pending")]
        public int EventsPending { get; set; }

        [JsonPropertyName("events_permanently_rejected")]
        public int EventsPermanentlyRejected { get; set; }

        [JsonPropertyName("active_zones")]
        public int ActiveZones { get; set; }

        [JsonPropertyName("last_error")]
        public string? LastError { get; set; }
    }

    private sealed record AiDangerZonePayload(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("is_active")] bool IsActive,
        [property: JsonPropertyName("polygon")] IReadOnlyList<AiPolygonPointPayload> Polygon);

    private sealed record AiPolygonPointPayload(
        [property: JsonPropertyName("x")] double X,
        [property: JsonPropertyName("y")] double Y);
}
