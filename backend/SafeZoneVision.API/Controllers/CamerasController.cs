using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafeZoneVision.API.Security;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Extensions;
using SafeZoneVision.Application.Common.Security;
using SafeZoneVision.Application.Contracts.Cameras;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Controllers;

[ApiController]
[Route("api/cameras")]
public sealed class CamerasController : ControllerBase
{
    private readonly SafeZoneDbContext _dbContext;

    public CamerasController(SafeZoneDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    [HttpGet]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(IReadOnlyList<CameraDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<CameraDto>>> GetAll(
        [FromQuery] Guid? siteId = null,
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        IQueryable<Camera> query = _dbContext.Cameras
            .AsNoTracking()
            .WhereNotDeleted();

        if (siteId.HasValue)
        {
            query = query.Where(c => c.SiteId == siteId.Value);
        }

        if (!includeInactive)
        {
            query = query.Where(c => c.IsActive);
        }

        var rows = await query
            .OrderBy(c => c.Name)
            .Select(c => new
            {
                c.Id,
                c.SiteId,
                SiteName = c.Site.Name,
                c.Name,
                c.SourceType,
                c.SourceUri,
                c.IsActive,
                ActiveDangerZoneCount = c.DangerZones.Count(z => !z.IsDeleted && z.IsActive),
                c.CreatedAtUtc,
                c.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken);

        List<CameraDto> result = rows
            .Select(r => new CameraDto(
                r.Id,
                r.SiteId,
                r.SiteName,
                r.Name,
                r.SourceType,
                UriCredentialMasker.MaskCredentials(r.SourceUri),
                r.IsActive,
                r.ActiveDangerZoneCount,
                r.CreatedAtUtc,
                r.UpdatedAtUtc))
            .ToList();

        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(CameraDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CameraDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        var row = await _dbContext.Cameras
            .AsNoTracking()
            .WhereNotDeleted()
            .Where(c => c.Id == id)
            .Select(c => new
            {
                c.Id,
                c.SiteId,
                SiteName = c.Site.Name,
                c.Name,
                c.SourceType,
                c.SourceUri,
                c.IsActive,
                ActiveDangerZoneCount = c.DangerZones.Count(z => !z.IsDeleted && z.IsActive),
                c.CreatedAtUtc,
                c.UpdatedAtUtc
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            throw new NotFoundException($"Camera '{id}' was not found.");
        }

        return Ok(new CameraDto(
            row.Id,
            row.SiteId,
            row.SiteName,
            row.Name,
            row.SourceType,
            UriCredentialMasker.MaskCredentials(row.SourceUri),
            row.IsActive,
            row.ActiveDangerZoneCount,
            row.CreatedAtUtc,
            row.UpdatedAtUtc));
    }

    [HttpPost]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(typeof(CameraDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CameraDto>> Create(
        [FromBody] CreateCameraRequest request,
        [FromServices] IValidator<CreateCameraRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        Site? site = await _dbContext.Sites
            .AsNoTracking()
            .WhereNotDeleted()
            .FirstOrDefaultAsync(s => s.Id == request.SiteId, cancellationToken);

        if (site is null)
        {
            throw new NotFoundException($"Site '{request.SiteId}' was not found.");
        }

        var camera = new Camera
        {
            Id = Guid.NewGuid(),
            SiteId = site.Id,
            Name = request.Name.Trim(),
            SourceType = request.SourceType,
            SourceUri = request.SourceUri.Trim(),
            IsActive = request.IsActive
        };

        _dbContext.Cameras.Add(camera);
        await _dbContext.SaveChangesAsync(cancellationToken);

        var dto = new CameraDto(
            camera.Id,
            camera.SiteId,
            site.Name,
            camera.Name,
            camera.SourceType,
            UriCredentialMasker.MaskCredentials(camera.SourceUri),
            camera.IsActive,
            ActiveDangerZoneCount: 0,
            camera.CreatedAtUtc,
            camera.UpdatedAtUtc);

        return CreatedAtAction(nameof(GetById), new { id = camera.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(typeof(CameraDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CameraDto>> Update(
        Guid id,
        [FromBody] UpdateCameraRequest request,
        [FromServices] IValidator<UpdateCameraRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        Camera? camera = await _dbContext.Cameras
            .WhereNotDeleted()
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (camera is null)
        {
            throw new NotFoundException($"Camera '{id}' was not found.");
        }

        Site? site = await _dbContext.Sites
            .AsNoTracking()
            .WhereNotDeleted()
            .FirstOrDefaultAsync(s => s.Id == request.SiteId, cancellationToken);

        if (site is null)
        {
            throw new NotFoundException($"Site '{request.SiteId}' was not found.");
        }

        camera.SiteId = site.Id;
        camera.Name = request.Name.Trim();
        camera.SourceType = request.SourceType;
        camera.IsActive = request.IsActive;

        if (!string.IsNullOrWhiteSpace(request.SourceUri))
        {
            string requestedUri = request.SourceUri.Trim();
            string existingMaskedUri = UriCredentialMasker.MaskCredentials(camera.SourceUri);
            bool existingHasCredentials = !string.Equals(camera.SourceUri, existingMaskedUri, StringComparison.Ordinal);

            if (UriCredentialMasker.ContainsMaskedPlaceholder(requestedUri)
                || (existingHasCredentials && string.Equals(requestedUri, existingMaskedUri, StringComparison.Ordinal)))
            {
                throw new BusinessValidationException(
                    nameof(UpdateCameraRequest.SourceUri),
                    "Maskelenmiş kaynak adresi gerçek adresin üzerine yazılamaz. Mevcut adresi korumak için SourceUri alanını boş bırakın veya yeni bir adres girin.");
            }

            camera.SourceUri = requestedUri;
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        int activeZoneCount = await _dbContext.DangerZones
            .AsNoTracking()
            .WhereNotDeleted()
            .CountAsync(z => z.CameraId == id && z.IsActive, cancellationToken);

        var dto = new CameraDto(
            camera.Id,
            camera.SiteId,
            site.Name,
            camera.Name,
            camera.SourceType,
            UriCredentialMasker.MaskCredentials(camera.SourceUri),
            camera.IsActive,
            activeZoneCount,
            camera.CreatedAtUtc,
            camera.UpdatedAtUtc);

        return Ok(dto);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        Camera? camera = await _dbContext.Cameras
            .WhereNotDeleted()
            .FirstOrDefaultAsync(c => c.Id == id, cancellationToken);

        if (camera is null)
        {
            throw new NotFoundException($"Camera '{id}' was not found.");
        }

        camera.IsDeleted = true;
        camera.DeletedAtUtc = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }
}
