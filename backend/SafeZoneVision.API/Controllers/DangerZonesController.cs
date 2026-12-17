using System.Text.Json;
using FluentValidation;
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
public sealed class DangerZonesController : ControllerBase
{
    private static readonly JsonSerializerOptions PolygonJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly SafeZoneDbContext _dbContext;
    private readonly IAiServiceGateway _aiGateway;

    public DangerZonesController(SafeZoneDbContext dbContext, IAiServiceGateway aiGateway)
    {
        _dbContext = dbContext;
        _aiGateway = aiGateway;
    }

    [HttpGet("api/cameras/{cameraId:guid}/danger-zones")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(IReadOnlyList<DangerZoneDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<DangerZoneDto>>> GetByCamera(
        Guid cameraId,
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        bool cameraExists = await _dbContext.Cameras
            .AsNoTracking()
            .WhereNotDeleted()
            .AnyAsync(c => c.Id == cameraId, cancellationToken);

        if (!cameraExists)
        {
            throw new NotFoundException($"Camera '{cameraId}' was not found.");
        }

        IQueryable<DangerZone> query = _dbContext.DangerZones
            .AsNoTracking()
            .WhereNotDeleted()
            .Include(z => z.Camera)
            .Where(z => z.CameraId == cameraId);

        if (!includeInactive)
        {
            query = query.Where(z => z.IsActive);
        }

        List<DangerZone> zones = await query
            .OrderBy(z => z.Name)
            .ToListAsync(cancellationToken);

        return Ok(zones.Select(MapToDto).ToList());
    }

    [HttpGet("api/danger-zones/{id:guid}")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(DangerZoneDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DangerZoneDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        DangerZone? zone = await _dbContext.DangerZones
            .AsNoTracking()
            .WhereNotDeleted()
            .Include(z => z.Camera)
            .FirstOrDefaultAsync(z => z.Id == id, cancellationToken);

        if (zone is null)
        {
            throw new NotFoundException($"DangerZone '{id}' was not found.");
        }

        return Ok(MapToDto(zone));
    }

    [HttpPost("api/cameras/{cameraId:guid}/danger-zones")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(typeof(DangerZoneDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DangerZoneDto>> Create(
        Guid cameraId,
        [FromBody] CreateDangerZoneRequest request,
        [FromServices] IValidator<CreateDangerZoneRequest> validator,
        CancellationToken cancellationToken)
    {
        if (request.CameraId != Guid.Empty && request.CameraId != cameraId)
        {
            throw new BusinessValidationException(
                nameof(CreateDangerZoneRequest.CameraId),
                "Route cameraId does not match request body CameraId.");
        }

        CreateDangerZoneRequest effectiveRequest = request with { CameraId = cameraId };
        await validator.ValidateAndThrowAsync(effectiveRequest, cancellationToken);

        Camera? camera = await _dbContext.Cameras
            .AsNoTracking()
            .WhereNotDeleted()
            .FirstOrDefaultAsync(c => c.Id == cameraId, cancellationToken);

        if (camera is null)
        {
            throw new NotFoundException($"Camera '{cameraId}' was not found.");
        }

        var zone = new DangerZone
        {
            Id = Guid.NewGuid(),
            CameraId = camera.Id,
            Name = effectiveRequest.Name.Trim(),
            IsActive = effectiveRequest.IsActive,
            PolygonCoordinatesJson = SerializePolygon(effectiveRequest.Polygon)
        };

        _dbContext.DangerZones.Add(zone);
        await _dbContext.SaveChangesAsync(cancellationToken);

        await SyncCameraZonesToAiAsync(camera.Id, cancellationToken);

        zone.Camera = camera;
        DangerZoneDto dto = MapToDto(zone);

        return CreatedAtAction(nameof(GetById), new { id = zone.Id }, dto);
    }

    [HttpPut("api/danger-zones/{id:guid}")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(typeof(DangerZoneDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DangerZoneDto>> Update(
        Guid id,
        [FromBody] UpdateDangerZoneRequest request,
        [FromServices] IValidator<UpdateDangerZoneRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        DangerZone? zone = await _dbContext.DangerZones
            .WhereNotDeleted()
            .Include(z => z.Camera)
            .FirstOrDefaultAsync(z => z.Id == id, cancellationToken);

        if (zone is null)
        {
            throw new NotFoundException($"DangerZone '{id}' was not found.");
        }

        zone.Name = request.Name.Trim();
        zone.IsActive = request.IsActive;
        zone.PolygonCoordinatesJson = SerializePolygon(request.Polygon);

        await _dbContext.SaveChangesAsync(cancellationToken);
        await SyncCameraZonesToAiAsync(zone.CameraId, cancellationToken);
        return Ok(MapToDto(zone));
    }

    [HttpDelete("api/danger-zones/{id:guid}")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        DangerZone? zone = await _dbContext.DangerZones
            .WhereNotDeleted()
            .FirstOrDefaultAsync(z => z.Id == id, cancellationToken);

        if (zone is null)
        {
            throw new NotFoundException($"DangerZone '{id}' was not found.");
        }

        zone.IsDeleted = true;
        zone.DeletedAtUtc = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);
        await SyncCameraZonesToAiAsync(zone.CameraId, cancellationToken);
        return NoContent();
    }

    private async Task SyncCameraZonesToAiAsync(Guid cameraId, CancellationToken cancellationToken)
    {
        List<DangerZone> activeZones = await _dbContext.DangerZones
            .AsNoTracking()
            .WhereNotDeleted()
            .Include(z => z.Camera)
            .Where(z => z.CameraId == cameraId && z.IsActive)
            .OrderBy(z => z.Name)
            .ToListAsync(cancellationToken);

        List<DangerZoneDto> activeDtos = activeZones.Select(MapToDto).ToList();
        AiZoneSyncResultDto syncResult = await _aiGateway.SyncCameraZonesAsync(cameraId, activeDtos, cancellationToken);

        Response.Headers["X-Ai-Sync-Status"] = syncResult.Status;
        Response.Headers["X-Ai-Sync-Message"] = Uri.EscapeDataString(syncResult.Message);
    }

    private static string SerializePolygon(IReadOnlyList<PolygonPointDto> polygon)
    {
        return JsonSerializer.Serialize(polygon, PolygonJsonOptions);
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
