using System.Buffers;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafeZoneVision.API.Security;
using SafeZoneVision.API.Services;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Extensions;
using SafeZoneVision.Application.Contracts.DangerZones;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Controllers;

[ApiController]
public sealed class CameraStreamsController : ControllerBase
{
    private const int StreamBufferSize = 16 * 1024;

    private static readonly JsonSerializerOptions PolygonJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SafeZoneDbContext _dbContext;
    private readonly IAiServiceGateway _aiGateway;
    private readonly ILogger<CameraStreamsController> _logger;

    public CameraStreamsController(
        SafeZoneDbContext dbContext,
        IAiServiceGateway aiGateway,
        ILogger<CameraStreamsController> logger)
    {
        _dbContext = dbContext;
        _aiGateway = aiGateway;
        _logger = logger;
    }

    [HttpGet("api/cameras/{cameraId:guid}/stream/status")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(CameraStreamStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CameraStreamStatusDto>> GetStreamStatus(
        Guid cameraId,
        CancellationToken cancellationToken)
    {
        await EnsureCameraExistsAsync(cameraId, cancellationToken);

        CameraStreamStatusDto status = await _aiGateway.GetCameraStatusAsync(cameraId, cancellationToken);
        return Ok(status);
    }

    [HttpGet("api/cameras/{cameraId:guid}/stream/mjpeg")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<IActionResult> ProxyMjpegStream(Guid cameraId)
    {
        CancellationToken cancellationToken = HttpContext.RequestAborted;
        await EnsureCameraExistsAsync(cameraId, cancellationToken);

        HttpResponseMessage upstreamResponse;
        try
        {
            upstreamResponse = await _aiGateway.OpenMjpegStreamAsync(cameraId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "Failed to connect to AI MJPEG stream for camera {CameraId} ({ExceptionType}).",
                cameraId,
                ex.GetType().Name);

            return Problem(
                title: "Bad Gateway",
                detail: "AI görüntü akışına bağlanılamadı.",
                statusCode: StatusCodes.Status502BadGateway);
        }

        using (upstreamResponse)
        {
            if (upstreamResponse.StatusCode == HttpStatusCode.NotFound)
            {
                return Problem(
                    title: "Not Found",
                    detail: "Kamera için aktif AI akışı bulunamadı.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            if (!upstreamResponse.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "AI MJPEG stream for camera {CameraId} returned status code {StatusCode}.",
                    cameraId,
                    (int)upstreamResponse.StatusCode);

                return Problem(
                    title: "Bad Gateway",
                    detail: "AI görüntü akışına bağlanılamadı.",
                    statusCode: StatusCodes.Status502BadGateway);
            }

            Response.StatusCode = StatusCodes.Status200OK;
            Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
            Response.Headers.CacheControl = "no-store, no-cache";
            Response.Headers["X-Accel-Buffering"] = "no";

            byte[] buffer = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
            try
            {
                await using Stream upstreamStream = await upstreamResponse.Content.ReadAsStreamAsync(cancellationToken);
                while (!cancellationToken.IsCancellationRequested)
                {
                    int bytesRead = await upstreamStream.ReadAsync(buffer.AsMemory(0, StreamBufferSize), cancellationToken);
                    if (bytesRead <= 0)
                    {
                        break;
                    }

                    await Response.Body.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    await Response.Body.FlushAsync(cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Client disconnected cleanly.
            }
            catch (IOException) when (cancellationToken.IsCancellationRequested)
            {
                // Client disconnected cleanly.
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            return new EmptyResult();
        }
    }

    [HttpPost("api/cameras/{cameraId:guid}/danger-zones/sync-ai")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(typeof(AiZoneSyncResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<AiZoneSyncResultDto>> SyncDangerZonesToAi(
        Guid cameraId,
        CancellationToken cancellationToken)
    {
        await EnsureCameraExistsAsync(cameraId, cancellationToken);

        List<DangerZone> activeZones = await _dbContext.DangerZones
            .AsNoTracking()
            .WhereNotDeleted()
            .Include(z => z.Camera)
            .Where(z => z.CameraId == cameraId && z.IsActive)
            .OrderBy(z => z.Name)
            .ToListAsync(cancellationToken);

        List<DangerZoneDto> activeDtos = activeZones.Select(MapToDto).ToList();
        AiZoneSyncResultDto result = await _aiGateway.SyncCameraZonesAsync(cameraId, activeDtos, cancellationToken);

        return Ok(result);
    }

    private async Task EnsureCameraExistsAsync(Guid cameraId, CancellationToken cancellationToken)
    {
        bool cameraExists = await _dbContext.Cameras
            .AsNoTracking()
            .WhereNotDeleted()
            .AnyAsync(c => c.Id == cameraId, cancellationToken);

        if (!cameraExists)
        {
            throw new NotFoundException($"Camera '{cameraId}' was not found.");
        }
    }

    private static IReadOnlyList<PolygonPointDto> DeserializePolygon(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<PolygonPointDto>();
        }

        return JsonSerializer.Deserialize<List<PolygonPointDto>>(json, PolygonJsonOptions)
               ?? new List<PolygonPointDto>();
    }

    private static DangerZoneDto MapToDto(DangerZone zone)
    {
        return new DangerZoneDto(
            zone.Id,
            zone.CameraId,
            zone.Camera?.Name ?? string.Empty,
            zone.Name,
            zone.IsActive,
            DeserializePolygon(zone.PolygonCoordinatesJson),
            zone.CreatedAtUtc,
            zone.UpdatedAtUtc);
    }
}
