using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafeZoneVision.API.Security;
using SafeZoneVision.Application.Common.Exceptions;
using SafeZoneVision.Application.Common.Extensions;
using SafeZoneVision.Application.Contracts.Sites;
using SafeZoneVision.Domain.Entities;
using SafeZoneVision.Infrastructure.Persistence;

namespace SafeZoneVision.API.Controllers;

[ApiController]
[Route("api/sites")]
public sealed class SitesController : ControllerBase
{
    private readonly SafeZoneDbContext _dbContext;

    public SitesController(SafeZoneDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    [HttpGet]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(IReadOnlyList<SiteDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<SiteDto>>> GetAll(
        [FromQuery] bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        IQueryable<Site> query = _dbContext.Sites
            .AsNoTracking()
            .WhereNotDeleted();

        if (!includeInactive)
        {
            query = query.Where(s => s.IsActive);
        }

        List<SiteDto> sites = await query
            .OrderBy(s => s.Name)
            .Select(s => new SiteDto(
                s.Id,
                s.Name,
                s.IsActive,
                s.Cameras.Count(c => !c.IsDeleted && c.IsActive),
                s.CreatedAtUtc,
                s.UpdatedAtUtc))
            .ToListAsync(cancellationToken);

        return Ok(sites);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PolicyNames.AllAuthenticatedRoles)]
    [ProducesResponseType(typeof(SiteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SiteDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        SiteDto? site = await _dbContext.Sites
            .AsNoTracking()
            .WhereNotDeleted()
            .Where(s => s.Id == id)
            .Select(s => new SiteDto(
                s.Id,
                s.Name,
                s.IsActive,
                s.Cameras.Count(c => !c.IsDeleted && c.IsActive),
                s.CreatedAtUtc,
                s.UpdatedAtUtc))
            .FirstOrDefaultAsync(cancellationToken);

        if (site is null)
        {
            throw new NotFoundException($"Site '{id}' was not found.");
        }

        return Ok(site);
    }

    [HttpPost]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(typeof(SiteDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SiteDto>> Create(
        [FromBody] CreateSiteRequest request,
        [FromServices] IValidator<CreateSiteRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        var site = new Site
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            IsActive = request.IsActive
        };

        _dbContext.Sites.Add(site);
        await _dbContext.SaveChangesAsync(cancellationToken);

        var dto = new SiteDto(
            site.Id,
            site.Name,
            site.IsActive,
            ActiveCameraCount: 0,
            site.CreatedAtUtc,
            site.UpdatedAtUtc);

        return CreatedAtAction(nameof(GetById), new { id = site.Id }, dto);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(typeof(SiteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SiteDto>> Update(
        Guid id,
        [FromBody] UpdateSiteRequest request,
        [FromServices] IValidator<UpdateSiteRequest> validator,
        CancellationToken cancellationToken)
    {
        await validator.ValidateAndThrowAsync(request, cancellationToken);

        Site? site = await _dbContext.Sites
            .WhereNotDeleted()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (site is null)
        {
            throw new NotFoundException($"Site '{id}' was not found.");
        }

        site.Name = request.Name.Trim();
        site.IsActive = request.IsActive;

        await _dbContext.SaveChangesAsync(cancellationToken);

        int activeCameraCount = await _dbContext.Cameras
            .AsNoTracking()
            .WhereNotDeleted()
            .CountAsync(c => c.SiteId == id && c.IsActive, cancellationToken);

        var dto = new SiteDto(
            site.Id,
            site.Name,
            site.IsActive,
            activeCameraCount,
            site.CreatedAtUtc,
            site.UpdatedAtUtc);

        return Ok(dto);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = PolicyNames.AdminOnly)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        Site? site = await _dbContext.Sites
            .WhereNotDeleted()
            .FirstOrDefaultAsync(s => s.Id == id, cancellationToken);

        if (site is null)
        {
            throw new NotFoundException($"Site '{id}' was not found.");
        }

        site.IsDeleted = true;
        site.DeletedAtUtc = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);
        return NoContent();
    }
}
